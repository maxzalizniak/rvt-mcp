# Автономні batch jobs для локальних workshared central-файлів Revit

Оновлено: 2026-08-18

## Мета і межі

Дослідження визначає безпечний контракт для автономної обробки локального
file-based workshared central RVT у персональному форку `rvt-mcp`. Базою
локального аналізу й реалізації є commit `b168b22` з персонального
`fork/main` (`batch/stagger-worker-starts`). `upstream/master` не є базою цієї
feature-гілки.

Погоджений користувацький сценарій: відкрити central через
`DetachAndPreserveWorksets`, виконати наявні batch steps і зберегти результат
як новий central за тим самим абсолютним шляхом та ім'ям. Щоб не писати
неперевірений result без recovery path, погоджена same-path поведінка
реалізується прямим Revit SaveAsCentral після verified immutable backup.

Перший етап не охоплює Autodesk Docs/BIM 360/cloud models, Revit Server,
UNC/mapped network shares і файлові системи, для яких не доведено lock,
same-volume replace та crash-recovery semantics.

### Scope формату

За остаточним рішенням користувача feature охоплює лише `.rvt`. `.rfa`, `.rte`
і `.rft` є explicit non-goals цього етапу. Усередині `.rvt` preflight має
розрізняти standalone project, file-based workshared central і workshared
local; ці стани не можна зводити до однієї save policy. Storage transports
(fixed disk, mapped/UNC, Revit Server, Autodesk Docs/cloud) є окремою віссю
можливостей і не можуть мати одну filesystem commit semantics.

Користувач підтвердив, що під `RBP` мається на увазі open-source
`bvn-architecture/RevitBatchProcessor` v1.12.1.

## Критерії оцінювання

- source не змінюється до завершення steps і початку direct SaveAs;
- збереження worksets і створення справжнього нового central;
- однозначні pre-commit та post-commit стани після crash/power loss;
- відсутність повторного destructive commit під час worker replacement/retry;
- локальний fixed-volume path, унікальний writer і контроль contention;
- сумісність із чинними `revit_start_file_job` / `revit_start_file_batch`;
- можливість unit/schema/golden/negative/runtime перевірки;
- відсутність нової runtime dependency та ліцензійного зчеплення з RBP.

## Пошукове покриття

### Прохід 1 — landscape scan без вибору

Зафіксовано чотири класи підходів без ранжування:

1. Відхиляти всі workshared inputs.
2. Відкривати detached і зберігати як окремий новий central.
3. Створювати й перевіряти staged central, потім контрольовано замінювати
   оригінал із backup та recovery journal.
4. Відкривати detached і напряму виконувати `SaveAs` в original path.

### Архітектурні гіпотези, зафіксовані між проходами

- **A — reject:** зберегти чинний `WORKSHARED_NOT_SUPPORTED`.
- **B — separate central:** `DetachAndPreserveWorksets` → steps →
  `SaveAsCentral=true` у новий explicit output.
- **C — staged replace:** створити sibling staged central, закрити й перевірити,
  зафіксувати backup/journal, потім виконати same-volume controlled replace.
- **D — direct overwrite:** `SaveAsCentral=true` одразу в original path.

### Прохід 2 — первинні джерела

Перевірено Autodesk Revit API 2026 для `OpenOptions`,
`DetachFromCentralOption`, `Document.SaveAs`, `SaveAsOptions`,
`WorksharingSaveAsOptions`, `BasicFileInfo` та worksharing management;
Microsoft Win32/.NET документацію для `ReplaceFile` / `File.Replace`; README і
фактичний Python source RevitBatchProcessor для open/save/close lifecycle.
Окремо прочитано локальні `FileJobManager`, `BatchWorkerHost`,
`BatchSupervisor`, contracts, policy tests, golden schema й `docs/file-jobs.md`
зі snapshot `b168b22`.

## Фактична поведінка Revit API

- `DetachAndPreserveWorksets` від'єднує відкриту модель від її central і
  зберігає worksharing/worksets.
- Для документа, відкритого detached, `Document.SaveAs` вимагає
  `WorksharingSaveAsOptions.SaveAsCentral=true`; інакше API кидає
  `ArgumentException`.
- `SaveAsCentral=true` означає, що нова модель зберігається як central, а не
  local. `SaveAsOptions.OverwriteExistingFile` лише дозволяє перезапис
  наявного target; він не надає transaction/recovery semantics.
- `MaximumBackups` керує Revit backups, але не замінює окремий перевірений
  rollback backup для commit protocol.
- `BasicFileInfo` дає format, worksharing status, `IsCentral` і `CentralPath`
  без відкриття документа; цього достатньо для preflight і post-save
  структурної перевірки, але не для доказу відсутності активних collaborators.
- Autodesk допускає Save As overwrite file-based central, однак рекомендує
  координований maintenance workflow і створення нових local copies після
  переміщення/перезбереження central. Це важливий operational risk: заміна
  central може зробити чинні local copies непридатними або застарілими.
- `File.Replace`/Win32 `ReplaceFile` вимагає, щоб replacement, original і
  backup були на одному volume. Документація описує часткові failure states,
  тому сам виклик не усуває потреби в journal і recovery classifier.
- Runtime spike на disposable local RVT довів, що `File.Replace(stage,
  original, ...)` непридатний для Revit central: `BasicFileInfo.IsCentral`
  лишається true, але embedded `CentralPath` лишається шляхом stage. Фізичне
  переміщення bytes не змінює central identity. Цю гіпотезу відхилено.

## Як RBP фактично працює

`bvn-architecture/RevitBatchProcessor` має два central open modes:
`Detach` і `CreateNewLocal`. У detach mode він створює `OpenOptions`, ставить
`DetachFromCentralOption.DetachAndPreserveWorksets` (або discard worksets за
окремою опцією), задає workset configuration та відкриває документ через
`Application.OpenDocumentFile` для Python/background processing або через
`OpenAndActivateDocument` для UI/Dynamo.

Host RBP передає detached `Document` task script і в `finally` закриває його
через `Document.Close(false)`. Отже, RBP сам не зберігає зміни detached model:
task script має явно викликати `Save`/`SaveAs`.

У source RBP helper `SaveAsNewCentral` створює `SaveAsOptions` з
`Compact=true`, `OverwriteExistingFile=overwrite` (default `true`),
`MaximumBackups=1`, а також `WorksharingSaveAsOptions` з
`SaveAsCentral=true`. Його convenience flow `DetachAndSaveModel` спочатку
копіює central у `detachedModelFilePath`, відкриває саме копію detached,
зберігає її як new central і relinquish ownership. Він не реалізує staged
replacement original, recovery manifest або idempotent post-crash commit.

Relinquish helper RBP відповідає Revit API pair
`RelinquishOptions` + `TransactWithCentralOptions`: після `SaveAsCentral` він
звільняє ownership у щойно створеному central. Для rvt-mcp це окрема
обов'язкова pre-commit phase; її failure лишає original незмінним.

Висновок: типова й helper-поведінка RBP найближча до варіанта B. RBP дає
низькорівневий helper з `OverwriteExistingFile=true`, тому довільний task
script технічно може обрати небезпечний target, але це не є готовим безпечним
replace protocol.

## Поточний lifecycle rvt-mcp на b168b22

- `FileJobManager` приймає `open_mode=auto|background|ui` та
  `save_mode=none|in_place|copy`, створює durable job directories і queue.
- `BatchWorkerHost` робить preflight через `BasicFileInfo` і контрольовано
  пропускає будь-який `IsWorkshared` з `WORKSHARED_NOT_SUPPORTED`.
- Для non-workshared він відкриває background/UI document, послідовно виконує
  handlers через чинний `CommandDispatcher`, перериває item на першому
  невдалому step, потім `Save` або `SaveAs`.
- Після close результат повторно читається через `BasicFileInfo`; перевіряються
  version, non-zero size, timestamp і numbered backup.
- `BatchSupervisor` атомарно claims pending item через move. Якщо worker падає,
  claimed item стає failed, а не повертається в pending. Replacement worker
  обробляє лише інші pending items. Це добра основа, але lifecycle item зараз
  не розрізняє `staged`, `commit_started`, `committed` і `recovery_required`.
- API/schema/golden tests уже snapshot-ять tool surface; нові параметри повинні
  бути additive з безпечними defaults.

## Порівняння рішень

| Рішення | Стан і актуальність | Ліцензія | Переваги | Обмеження | Відповідність |
|---|---|---|---|---|---|
| A — reject | Чинна поведінка форка | Власний код | Нульовий ризик central overwrite | Не виконує мету | Baseline/fallback |
| B — separate new central | Прямо підтримане Revit API; відповідає RBP helper flow | Власний код, без dependency | Original завжди недоторканий; просте recovery; справжній central | Не виконує погоджену вимогу same-path | Безпечна альтернатива, не обрана |
| C — staged Revit cutover | Stage validation + second Revit save | Власний код | Correct embedded `CentralPath` | Подвійний open/save, складніший recovery | Не обрано |
| D — direct overwrite + verified backup | API дозволяє; runtime підтверджено | Власний код | RBP-подібний простий lifecycle; correct `CentralPath` | Не atomic; після save boundary retry заборонено | Погоджений default |
| Вбудувати/викликати RBP | v1.12.1; Revit 2015–2026; підтримка community | GPL-3.0 | Готовий batch/process isolation | Python/Dynamo contract, агресивні dialogs, окрема інсталяція; немає потрібного replace journal | Лише reference/A-B tool |

## Корисні архітектурні підходи

1. Revit не торкається source до завершення steps; до open уже існує verified
   immutable backup.
2. Backup і journal є sibling paths на тому самому fixed local volume.
3. До commit використовувати source fingerprint; для replace mode — SHA-256,
   size, last-write time, Revit format і central identity. Повторно перевіряти
   його безпосередньо перед заміною.
4. Один durable per-target lease запобігає конфлікту між workers цього
   продукту. Він не доводить відсутність стороннього Revit/local user, тому
   replace додатково потребує explicit maintenance-window acknowledgement.
5. Recovery classifier має дивитися на hashes source/result/backup і manifest,
   а не сліпо повторювати commit.

## Рекомендація

За рішенням користувача D з verified backup є default для central і local
workshared inputs:
`workshared_mode=detach_preserve_worksets` і
`workshared_save_mode=replace_original_central`. `workshared_mode=reject`
лишається explicit opt-out. До open створюється verified immutable backup.
Revit відкриває detached document, виконує steps і напряму зберігає його через
`SaveAsCentral` у source path. Після close обов'язкова перевірка
`CentralPath == source path`. `direct_save_started` є destructive boundary:
worker replacement не повторює SaveAs, а ambiguous state потребує recovery з
backup. Runtime smoke на disposable local RVT підтвердив цей lifecycle.

### Матриця `.rvt` inputs

| Input | Processing/save strategy | Доля source |
|---|---|---|
| Standalone `.rvt` | Чинний normal open + обраний `save_mode` | Відповідно до `none|in_place|copy` |
| Local fixed-disk file-based central `.rvt` | Verified backup → detach/preserve → direct SaveAsCentral | Source path лишається central |
| Workshared local `.rvt` | Verified backup → detach/preserve → direct SaveAsCentral | Input path стає новим file-based central; upstream central не змінюється |

Новий central є частиною product lifecycle для workshared local input;
disposable central із immutable baseline є частиною runtime acceptance
fixture. Це не дозвіл публікувати результат у
Revit Server, cloud або назад на mapped/UNC storage: для таких destinations
потрібні окремі transport-specific publish semantics.

## Вплив на прототип

- розширити `FileJobDefinition` additive параметрами workshared policy;
- винести pure preflight/path/output policy для unit tests;
- додати workshared open/save strategy у `BatchWorkerHost`, не дублюючи
  dispatcher або supervisor;
- додати lifecycle phases, per-target lease, backup, recovery classifier і
  заборону destructive retry до item result та supervisor;
- оновити tool descriptions, golden snapshots і `docs/file-jobs.md`;
- runtime перевіряти лише на спеціально створеній малій disposable workshared
  central-копії з immutable baseline; створення цієї fixture є частиною
  acceptance workflow, а не перетворенням production input.

## Ризики й відкриті питання

- Підтверджено: `RBP` — `bvn-architecture/RevitBatchProcessor` v1.12.1.
- Підтверджено product intent: результат має замінити central за тим самим
  абсолютним шляхом та ім'ям.
- Погоджено `open_all` як default; `close_all` і `last_viewed` лишаються
  explicit options.
- Upgrade central створює нову Revit-version identity; existing local copies не
  повинні використовуватися після cutover. Погоджено explicit
  `allow_version_upgrade=false` за замовчуванням.
- External links не обробляються як окремі models; missing/unloaded links треба
  звітувати, а не мовчки переписувати.
- Model steps можуть мати зовнішні side effects (exports). Відмова central save
  відкидає in-memory model changes, але не може rollback зовнішні файли.
- Немає надійного локального API-доказу, що жоден collaborator не працює з
  central. Користувач свідомо обрав direct SaveAs як product default;
  реалізація все одно
  повинна відмовлятися при відомому contention і документувати необхідність
  maintenance window.
- `.rfa`, `.rte` і `.rft` явно не входять у цей feature contract.
- Workshared local input автоматично замінюється новим file-based central на
  тому самому input path; його upstream central не змінюється.

## Джерела

- https://github.com/bvn-architecture/RevitBatchProcessor — README, central
  modes, release/support status, GPL-3.0; перевірено 2026-08-18.
- https://raw.githubusercontent.com/bvn-architecture/RevitBatchProcessor/master/BatchRvtUtil/Scripts/revit_file_util.py — open/save helpers,
  `SaveAsNewCentral`, `DetachAndSaveModel`; source; перевірено 2026-08-18.
- https://raw.githubusercontent.com/bvn-architecture/RevitBatchProcessor/master/BatchRvtUtil/Scripts/revit_script_util.py — detached lifecycle і
  `Close(false)`; source; перевірено 2026-08-18.
- https://help.autodesk.com/view/RVT/2026/ENU/?guid=4f5d4de3-7c57-890a-e158-329ae1be884b — `DetachFromCentralOption`; офіційна API reference;
  перевірено 2026-08-18.
- https://help.autodesk.com/view/RVT/2026/ENU/?guid=c0004971-3810-eeb8-72bd-e116886ec3c8 — `OpenOptions`; офіційна API reference;
  перевірено 2026-08-18.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/b213ac5b-8453-abb7-9853-4861ce8b189f.htm —
  `WorksharingSaveAsOptions`; офіційна API reference; перевірено 2026-08-18.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/f0b5d969-3e86-b433-e2f8-a01292738c85.htm —
  `SaveAsCentral`; офіційна API reference; перевірено 2026-08-18.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/df74c7e1-a98a-7751-676a-e9b074566f62.htm —
  `Document.SaveAs` exceptions/remarks; офіційна API reference; перевірено
  2026-08-18.
- https://help.autodesk.com/view/RVT/2026/ENU/?guid=f8eecf56-8b25-4140-d66e-c87f0d664ee1 — `SaveAsOptions`; офіційна API reference;
  перевірено 2026-08-18.
- https://help.autodesk.com/view/RVT/2025/ENU/?guid=475edc09-cee7-6ff1-a0fa-4e427a56262a — `BasicFileInfo`; офіційна API reference;
  перевірено 2026-08-18.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-Collaborate/files/GUID-9AE28D47-8A56-466D-8F59-902322C44533.htm — saving file-based central;
  офіційна документація; перевірено 2026-08-18.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-Collaborate/files/GUID-FEF7FBAF-76EA-44B8-ABEF-C8BBF7BD97AE.htm — coordinated move/resave central;
  офіційна документація; перевірено 2026-08-18.
- https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-replacefilea — `ReplaceFile` states і same-volume rule; офіційна Win32
  документація; перевірено 2026-08-18.
- https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace?view=net-9.0 — `.NET File.Replace`; офіційна документація; перевірено
  2026-08-18.

## Історія змін

- 2026-08-18 — Два проходи research, перевірка RBP source, Autodesk API,
  Windows replace semantics і локального batch lifecycle `b168b22`.
- 2026-08-18 — Підтверджено точний RBP і змінено рекомендацію на explicit
  staged same-path central replacement відповідно до рішення користувача.
- 2026-08-18 — `detach_preserve_worksets` + staged same-path replacement
  погоджено як default для central inputs; `reject` залишено opt-out.
- 2026-08-18 — Disposable runtime spike відхилив `File.Replace`: embedded
  `CentralPath` лишився stage path. Запропоновано Revit-owned final SaveAs
  cutover; потрібен оновлений Gate 2.
- 2026-08-18 — Погоджено й runtime-підтверджено direct Revit SaveAsCentral
  після verified backup; final `CentralPath` дорівнює source path.
