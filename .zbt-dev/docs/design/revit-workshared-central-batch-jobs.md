# Design proposal: workshared central batch jobs

Статус: Gate 2 погоджено — direct Revit SaveAsCentral із verified backup

Дата: 2026-08-18

База реалізації: `b168b22` (`fork/main`, `batch/stagger-worker-starts`).
Реалізація ведеться в локальній гілці
`batch/workshared-central-replace`; commit/push/install/deploy не виконувалися.

## Gate 1 — feature contract

### Проблема і користувач

BIM/Revit automation operator має автономно виконувати наявні rvt-mcp batch
steps над локальними file-based workshared central RVT, не наражаючи original
central на частково збережений результат або повторний destructive commit.

### Goals

- default `DetachAndPreserveWorksets` для нових central jobs та explicit
  `workshared_mode=reject` для відмови;
- виконання steps через чинний `CommandDispatcher` в ізольованому worker;
- прямий Revit `SaveAsCentral` за початковим абсолютним шляхом original;
- обов'язковий verified immutable backup та recovery journal;
- durable lifecycle phases, чесні failures і безпечні worker replacements;
- additive API/schema migration та документація;
- runtime acceptance лише на disposable small workshared copy.

### Non-goals першого етапу

- Autodesk Docs/BIM 360/cloud models;
- Revit Server;
- UNC, mapped network drives і довільні network shares;
- доведення відсутності всіх Revit collaborators через евристику;
- прямий in-place `Save`/`SaveAs` original central без verified backup;
- автоматичний retry destructive commit;
- production central, великі або цінні smoke models.
- `.rfa`, `.rte` та `.rft`;

### Матриця підтримуваних `.rvt`

1. Standalone `.rvt`: чинний `save_mode=none|in_place|copy`.
2. Local fixed-disk file-based central `.rvt`: verified backup і прямий Revit
   `SaveAsCentral` за тим самим шляхом.
3. Workshared local `.rvt`: `DetachAndPreserveWorksets`, verified backup і
   прямий `SaveAsCentral`. Input path стає новим central; upstream central, з
   якого local був створений, не змінюється.

Третій сценарій не є publish/synchronize operation. Revit Server, cloud і
mapped/UNC destination залишаються поза commit scope.

### Acceptance criteria для MVP

1. Default для workshared inputs — direct same-path processing; explicit
   `workshared_mode=reject` повертає `WORKSHARED_NOT_SUPPORTED`.
2. Default detach mode приймає local fixed-volume workshared file, який
   `BasicFileInfo` визначає як central або local. Для central normalized
   `CentralPath` має відповідати source; для local upstream `CentralPath`
   записується для аудиту, але не є target.
3. До відкриття Revit створено, flushed і hash-verified immutable backup.
4. Worker відкриває з `DetachAndPreserveWorksets`, виконує всі steps і лише
   після їх успіху викликає `SaveAsCentral=true` з overwrite у source path.
5. Безпосередньо перед SaveAs source fingerprint не змінився.
6. Final central створюється самим Revit через `SaveAsCentral` безпосередньо
   за початковим абсолютним шляхом; `CentralPath` дорівнює цьому шляху.
7. За open/step failure source byte-for-byte не змінений; save/close ambiguity
   після `direct_save_started` переходить у `recovery_required`.
8. Worker crash залишає item recovery-readable; replacement worker ніколи не
   повторює item із `direct_save_started` або пізнішою phase.
9. Unit, schema, golden, negative docs tests пройдені; runtime позитивний і
   щонайменше один негативний сценарій перевірені на disposable fixture.

## Варіанти

### A — reject workshared

Зберігає чинну безпеку, але не дає нової можливості. Лишається explicit
opt-out і fallback.

### B — detach + create new central — безпечна альтернатива, не обрана

Original відкривається read-only у сенсі workflow через detached open; Revit
зберігає результат у новий output. Commit у original path відсутній, тому
crash recovery обмежується cleanup/inspection stage output.

### C — staged/filesystem replacement — відхилено runtime-тестом

Runtime test 2026-08-18 довів, що `File.Replace` переносить bytes, але лишає
embedded `CentralPath` рівним stage path. Такий final не відповідає контракту.

### D — direct detach + verified backup + SaveAs original — обрано

Це RBP-подібна проста поведінка. Вона не є atomic, тому перед open створюється
verified immutable backup, а `direct_save_started` є destructive boundary без
автоматичного retry. Runtime smoke підтвердив правильний final `CentralPath`.

## Рекомендований API контракт

Зберегти чинні параметри й додати optional additive поля:

```text
workshared_mode = detach_preserve_worksets | reject       default detach_preserve_worksets
workshared_save_mode = replace_original_central           default replace_original_central
save_mode = none | in_place | copy                        unchanged; non-workshared only
workset_open_mode = open_all | close_all | last_viewed    default open_all
allow_version_upgrade = false                             default false
```

Rules:

- Нові jobs явно записують default
  `workshared_mode=detach_preserve_worksets` і
  `workshared_save_mode=replace_original_central` у `job.json`.
- `workshared_mode=reject` є явною opt-out поведінкою.
- Legacy `save_mode` не керує central-файлами й не змінює поведінку
  non-workshared inputs.
- Result path завжди дорівнює canonical source path; backup/manifest отримують
  unique sibling names із стабільного `commit_id`.
- source format новіший за target завжди відхиляється; старіший потребує
  `allow_version_upgrade=true`. Після upgrade existing locals не можна
  вважати сумісними з новим central.
- `open_all` обрано default для коректності handlers. `close_all` і
  `last_viewed` є explicit resource optimizations; step, який очікує закритий
  або відсутній workset element, має завершитися чесною помилкою.

Не дозволяти цей mode через legacy `save_mode=in_place`: destructive central
semantics мають бути видимими в точній назві параметра й tool description.

## Preconditions і invariants

### Спільні

- absolute `.rvt` path; no UNC; drive type `Fixed`; canonicalized path;
- no reparse-point escape до unsupported storage;
- source існує, доступний для читання й запису та проходить короткий exclusive
  access probe до відкриття;
- `BasicFileInfo.IsWorkshared` і рівно один підтримуваний kind: central або
  local;
- для central normalized `CentralPath == source path`; для local upstream
  `CentralPath` ніколи не використовується як write target;
- target Revit 2022–2027 і version rules виконані;
- рівно один item у всіх active jobs може володіти target output/source lease;
- source fingerprint записано до open і повторно після steps/до save policy.

### Додаткові для same-path replacement

- backup і manifest є sibling artifacts на тому самому volume;
- достатній вільний простір для verified backup, Revit save working space,
  growth allowance і 256 MiB fixed margin;
- exclusive durable lease створено через create-new semantics;
- best-effort exclusive file-open probe успішний;
- operator runbook вимагає, щоб users синхронізувалися, relinquished і
  припинили роботу; автоматизований preflight не подається як доказ цього;
- source SHA-256/size/timestamp/format/central identity не змінилися прямо
  перед commit;
- жоден Revit document у відомих rvt-mcp targets не відкрив source, але ця
  перевірка не подається як глобальний доказ відсутності users.

## Revit save lifecycle і same-path commit

1. Preflight source, reserve target lease, write phase `prepared`.
2. Copy/flush/hash source у unique immutable backup; phase `backup_verified`.
3. `OpenDocumentFile(ModelPath, OpenOptions)` з
   `DetachAndPreserveWorksets`, audit/workset options; phase `opened_detached`.
4. Execute existing handlers sequentially. На першому failure —
   `steps_failed`, close without save; external side effects перерахувати.
5. Повторно перевірити source fingerprint. Після всіх успішних steps створити
   `SaveAsOptions`: `OverwriteExistingFile=true`, explicit `MaximumBackups`, `Compact` за
   контрактом; встановити `WorksharingSaveAsOptions.SaveAsCentral=true`.
6. Persist `direct_save_started`, виконати `SaveAs(sourcePath)`, записати
   `saved_as_central`; викликати
   `WorksharingUtils.RelinquishOwnership` з `RelinquishOptions(true)` і
   `TransactWithCentralOptions`, phase `ownership_relinquished`; close without
   additional save.
7. Повторно прочитати source через `BasicFileInfo`; перевірити central, format,
   normalized central path, size, timestamp і result hash.
8. Після підтвердження нового central за original path записати `committed` і
   `post_commit_verified`; backup та manifest зберегти за retention policy.

## Failure semantics

- **Newer-version source:** `SOURCE_VERSION_NEWER_THAN_TARGET`, pre-open.
- **Upgrade без opt-in:** `VERSION_UPGRADE_NOT_ALLOWED`, pre-open.
- **Workshared local input:** підтримується і стає новим file-based central за
  input path; upstream central не змінюється.
- **Workshared input, який не є ні local, ні central:**
  `WORKSHARED_LOCAL_OR_CENTRAL_REQUIRED`.
- **Unsupported storage/reparse/network:** `UNSUPPORTED_STORAGE`.
- **Lock contention:** `TARGET_LEASE_UNAVAILABLE`; без retry destructive phase.
- **Missing/closed worksets:** step-level failure; ніколи не перемикати policy
  або повторно відкривати з іншою configuration мовчки.
- **Links:** linked documents не batch-process-яться і не resave-яться;
  missing/unloaded links та related dialogs логуються. Host output може
  зберегти ті самі references; automatic path rewrite заборонено.
- **Step failure/partial success:** model changes попередніх steps відкидаються
  через close without save. Exports/web/file side effects не rollback-яться й
  мають бути видимі у per-step results.
- **Crash до `direct_save_started`:** source незмінений; item failed, backup
  збережено.
- **Crash під час/після direct SaveAs:** item переходить у
  `recovery_required`; worker не повторює SaveAs. Valid final можна прийняти,
  invalid final відновлюється explicit recovery з immutable backup.

## Commit/recovery protocol

Manifest зберігається atomic-write у job directory та sibling source directory
і містить `job_id`, `item_id`, `commit_id`, canonical paths, source/backup/
result fingerprints, target version і monotonically advancing phase:

```text
prepared
backup_verified
opened_detached
steps_succeeded
direct_save_started
saved_as_central
ownership_relinquished
committed
post_commit_verified
recovery_required
```

Protocol:

1. Copy source у unique immutable sibling backup, flush, hash і verify.
2. Open detached, execute steps, revalidate source fingerprint.
3. Persist `direct_save_started`; виконати Revit `SaveAsCentral` у source path.
4. Persist `saved_as_central`, relinquish, close, verify `IsWorkshared`,
   `IsCentral`, target format та normalized `CentralPath == source path`.
5. Лише після цієї перевірки записати result hash і
   `committed`/`post_commit_verified`.
6. Будь-який crash від `direct_save_started` є `recovery_required`; worker не
   повторює SaveAs автоматично.
7. Якщо final missing/invalid, explicit recovery відновлює source з immutable
   backup; якщо final valid і його persisted result hash збігається, classifier
   може завершити commit без повторного destructive save.

Supervisor ніколи не повертає item з `direct_save_started` або пізнішою phase у
`pending`. Replacement workers можуть обробляти інші items, але цей item
переходить лише через recovery classifier. Retry steps створює новий item і
дозволений тільки для pre-commit terminal failure.

Backup naming:

```text
<stem>.rvt-mcp-backup.<commit_id>.rvt
.<stem>.rvt-mcp-manifest.<commit_id>.json
```

Cleanup відбувається лише після `post_commit_verified` і retention period.
Verified backup та manifest ніколи не видаляються як частина worker success;
це окрема explicit cleanup operation/runbook.

## Concurrency та idempotency

- Worker preflight відхиляє collision похідних backup/manifest paths;
  create-new lease серіалізує active jobs по canonical source path.
- Per-target create-new lease захищає queue від duplicate writers.
- `item_id` і `commit_id` стабільні; filesystem names не генеруються заново на
  retry/recovery.
- Existing supervisor policy «crashed claimed item = failed» зберігається.
- `completed` є terminal; жоден replacement worker не може claim item з
  completed/failed/recovery directories.
- Невідомий результат replace ніколи не маскується повторним запуском steps.

## Compatibility і migration

- Default для нових central jobs змінюється свідомо:
  `workshared_mode=detach_preserve_worksets` і
  `workshared_save_mode=replace_original_central`. Existing `save_mode`,
  `open_mode`, `worker_count` і `worker_start_delay_ms` для non-workshared не
  змінюються.
- Persisted job schema додає optional fields. Readers трактують їх відсутність
  у старому `job.json` як legacy reject behavior; лише нові API calls отримують
  новий default. Це не перетворює незавершену стару job на destructive job.
- Tool descriptions і golden `tools-list*.json` змінюються лише разом із code.
- Existing non-workshared tests мають пройти без snapshot behavior changes,
  крім additive properties.
- Job directories не мігруються in place. Legacy unfinished jobs не отримують
  workshared recovery semantics.

## Test plan після Gate 2

### Pure/unit

- mode matrix і safe defaults;
- local fixed path, UNC/mapped/reparse rejection;
- central/local/non-workshared `BasicFileInfo` policy abstraction;
- duplicate source targets і collision backup/manifest paths;
- version upgrade rules;
- manifest phase transition state machine;
- source/result/backup hash recovery classifier;
- supervisor never retries `direct_save_started+`;
- failure codes і redaction.

### Schema/golden/docs

- `revit_start_file_job` і `revit_start_file_batch` additive schema snapshots;
- descriptions/examples і migration notes;
- negative contract documented.

### Runtime — лише після окремого погодження test copy

Створити маленький disposable workshared central у погодженій версії Revit та
immutable baseline. Не використовувати production model.

1. Positive: verified backup, detach, one small model mutation, direct Revit
   SaveAs; reopen source path and verify central/worksets/result;
   backup hash equals baseline source hash.
2. Step failure: source hash unchanged, backup доступний.
3. Lock contention або duplicate target: rejected before Revit open.
4. Wrong target/newer source/upgrade without opt-in: rejected.
5. Missing/unloaded link і workset policy: explicit result/dialog evidence.
6. Worker kill до save і після `direct_save_started`: no automatic
   re-execution, correct phase/recovery result.
7. Source mutation before commit, power-loss simulation на кожній phase,
   interrupted direct-SaveAs states, backup restore і post-commit no-retry.

## Rollout і rollback

Mode є default для нових central jobs, а `reject` — opt-out. Його не релізити
без recovery command/runbook,
перевіреного backup restore та повного destructive test matrix на disposable
storage/model. Кожен реальний same-path job проходить Gate 3 із точною ціллю й
backup plan. Install/deploy, commit, push, merge і upstream interaction
потребують окремого дозволу.

## Gate 2 — рішення користувача

Погоджено:

1. `RBP` означає `bvn-architecture/RevitBatchProcessor` v1.12.1.
2. Результат стає central за тим самим абсолютним шляхом та ім'ям original.
3. Попередня реалізація `File.Replace` відхилена runtime-тестом через хибний
   embedded `CentralPath`.
4. Для нових central jobs default — `detach_preserve_worksets` +
   `replace_original_central`; `reject` є opt-out.
5. Design defaults, які не були окремо змінені: `open_all` і
   `allow_version_upgrade=false`.
6. Scope форматів обмежено `.rvt`; `.rfa`, `.rte`, `.rft` є non-goals.
7. Для workshared local `.rvt` продукт автоматично перетворює input path на
   новий file-based central через verified-backup/direct-SaveAs protocol;
   upstream central не змінюється.
8. Погоджено спрощений lifecycle: verified immutable backup → detach/preserve →
   steps → direct Revit `SaveAsCentral` у source path → `CentralPath`
   verification. Після `direct_save_started` destructive retry заборонено.

Runtime smoke на disposable workshared local copy успішно підтвердив direct
SaveAs і правильний final `CentralPath`; production source не використовувався.
