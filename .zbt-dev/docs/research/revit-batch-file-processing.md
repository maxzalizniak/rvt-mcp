# RevitBatchProcessor як backend для пакетного оновлення RVT

Оновлено: 2026-08-17

## Мета й критерії

З'ясувати, чому RevitBatchProcessor (RBP) стабільно виконує пакетні операції,
чим його lifecycle відрізняється від поточних команд `rvt-mcp`, що варто
перенести до форка, і чи доцільно вбудувати RBP у файловий workflow.

Критерії порівняння:

- надійність відкриття старих моделей у Revit 2025;
- відсутність залежності від активного `UIDocument`;
- ізоляція падіння або витоку пам'яті на одному файлі;
- контроль модальних вікон без Computer Use;
- коректний нагляд за довгим оновленням;
- відновлення черги після падіння;
- придатність до MCP та ліцензійні наслідки.

## Охоплення пошуку

Перший прохід розглянув чотири класи рішень без ранжування:

1. UI lifecycle через `UIApplication.OpenAndActivateDocument` у вже запущеному
   інтерактивному Revit.
2. Фоновий database lifecycle через `Application.OpenDocumentFile`.
3. Окремий керований Revit-процес із add-in, IPC і чергою файлів.
4. Native UI/journal-відкриття через команду Revit.

Другий прохід перевірив код RBP: запуск процесу, bootstrap add-in, відкриття та
закриття документа, запис прогресу, timeout-и, Revit API dialog event і
Win32/UI Automation dialog detector.

## Архітектурні гіпотези

1. Використовувати RBP без змін як зовнішній batch-backend, а MCP лише формує
   список файлів і читає результат.
2. Перенести до `rvt-mcp` фонове відкриття `Application.OpenDocumentFile`, не
   копіюючи весь RBP.
3. Залишити інтерактивні команди MCP, але додати окремий ізольований batch-worker
   для оновлення папок.
4. Скопіювати або вбудувати код RBP безпосередньо у форк `rvt-mcp`.

## Як RBP фактично працює

RBP — не макрос, який натискає File > Open. Зовнішній `BatchRvt.exe` формує
дані сеансу, запускає новий `Revit.exe` і передає параметри через змінні
середовища, progress-файл, anonymous pipe та файли результату. Add-in
завантажується на старті Revit і одразу піднімає `ExternalEvent`, у якому
запускається script host.

Для звичайного Python task script типовий `OpenInUI=false`. RBP викликає
`uiapp.Application.OpenDocumentFile(...)`, отримує `Autodesk.Revit.DB.Document`
лише в пам'яті, передає його task script, а потім закриває через
`Document.Close(false)`. Скрипт повинен сам викликати `Save` або `SaveAs`, якщо
зміни треба записати. `UIDocument`, активний вид і UI-активація для цього шляху
не потрібні.

Для Dynamo RBP відкриває документ у UI через `OpenAndActivateDocument`, тому
Dynamo-режим завжди використовує окремий Revit-сеанс на файл: активний
UI-документ не можна так само просто закрити або перемкнути через API.

Чергу можна виконувати в одному Revit для файлів однієї версії або в окремому
Revit на кожен файл. Після падіння progress-файл дозволяє зовнішньому процесу
запустити новий Revit і продовжити з наступного необробленого елемента.

## Порівняння з поточним MCP lifecycle

| Властивість | Поточний `rvt-mcp` | RBP Python/background | Native File > Open |
|---|---|---|---|
| Контекст | Вже запущений інтерактивний Revit | Новий керований Revit-процес | Інтерактивна команда Revit |
| Відкриття | `UIApplication.OpenAndActivateDocument(path)` | `Application.OpenDocumentFile(path/options)` | Внутрішній UI pipeline Revit |
| Результат | Потрібен успішний `UIDocument` і активація виду | Достатньо `DB.Document` у пам'яті | Активний UI-документ |
| Закриття | Lifecycle-команда повинна керувати активним документом | Фоновий документ можна `Close(false)` | Ручне/UI-закриття |
| Ізоляція | Збій зачіпає робочий Revit користувача | Можна мати процес на файл | Немає batch-ізоляції |
| Відновлення черги | Поточна синхронна MCP-операція | Progress-файл і перезапуск сеансу | Немає |
| Діалоги Revit API | Scoped allowlist; невідомі чекають користувача | Переважно автоматичний `OverrideResult` | Рішення користувача |
| Інші Windows-діалоги | Поки не всі покриті | Win32/UI Automation polling кожні ~0,25 с | Рішення користувача |
| Довга операція | `ProgressChanged` + sliding inactivity watchdog | За замовчуванням per-file timeout `0`; опційний фіксований timeout | Без batch timeout |

Поточний форк викликає `OpenAndActivateDocument` у
`DocumentLifecycleCoordinator`. У проблемному тесті довге читання/upgrade
закінчилося `Opening was canceled`, тому `UIDocument` не було отримано. Ручний
native-open тієї самої вихідної моделі пройшов відновлення й завершився
успішно. RBP background усуває UI-активацію з рівняння, але все одно використовує
Revit API `OpenDocumentFile`; тому не можна вважати доведеним, що він обійде
саме `ArchiveException 105`, доки не буде A/B тесту на цій копії моделі.

## Як RBP обробляє зависання і діалоги

RBP має два незалежні канали:

- всередині Revit підписується на `DialogBoxShowing` і за замовчуванням
  повертає `IDOK`, з окремими результатами для кількох відомих dialog ID;
- зовнішній monitor опитує Windows-вікна процесу, знаходить кнопки через
  Win32/UI Automation і натискає `OK`, `Close`, `No`, `Always Load` та інші
  відомі тексти. Невідомий діалог теж часто отримує першу відповідну кнопку.

Це не Computer Use і не аналіз пікселів: використовуються handles, класи
контролів, заголовки та тексти кнопок ОС. Але така політика локалізована,
залежить від структури вікна і є надто агресивною для нашої вимоги
«allowlist автоматично, невідоме — рішення користувача». README RBP прямо
попереджає, що автоматичне розпізнавання переважно розраховане на англійський
Revit; у коді є лише окремі іспанські доповнення.

`Process.Responding` перевіряється кожні 0,25 с, але десятисекундна
нечутливість лише логується як busy/unresponsive — сама по собі вона не є
причиною kill. Progress-файл оновлюється на межі файлів, а не від відсотків
нижнього progress bar Revit. Опційний `per_file_timeout` є фіксованим часом від
початку файла; за замовчуванням він дорівнює `0` (вимкнений). Окремо є 5 хвилин
на початок script host і 10 хвилин на вихід Revit після появи результатів.

Отже, RBP краще ізолює процес, але його liveness-нагляд за одним великим
upgrade менш точний за наш `ProgressChanged` + 60-секундний sliding watchdog.

## Що варто перейняти

1. **Окремий batch lifecycle без UI.** Для оновлення папки відкривати модель
   через `Application.OpenDocumentFile`, зберігати й закривати як `DB.Document`.
2. **Ізоляцію процесу на файл як безпечний режим.** Падіння однієї моделі не
   повинно закривати робочий Revit і блокувати решту черги.
3. **Durable job state.** Записувати `queued/opening/opened/saving/completed/error`
   та шлях до поточного файла, щоб після crash продовжити чергу контрольовано.
4. **Два рівні modal detection.** Спочатку офіційний `DialogBoxShowing`; для
   вікон, яких API не бачить, — Windows UI Automation/Win32 detector без
   Computer Use. На відміну від RBP, невідомі вікна не натискати.
5. **Версійний preflight.** Читати `BasicFileInfo` до запуску Revit, групувати
   файли за версією і відкидати backup-файли до черги.
6. **IPC і журналювання.** Передавати події, діалоги, progress і результат
   назовні, не покладаючись на стан видимого вікна.

Не варто переносити generic «натисни OK/Close/No», фіксований per-file timeout
або визначення справжнього прогресу через `Process.Responding`.

## Варіанти інтеграції

| Варіант | Переваги | Недоліки | Висновок |
|---|---|---|---|
| Запускати встановлений `BatchRvt.exe` з MCP | Найшвидше отримуємо перевірену ізоляцію, чергу та dialog detector | Окрема інсталяція, IronPython task script, формат settings/logs, агресивна dialog policy, важче повернути структурований MCP progress | Добрий A/B прототип, не основний backend |
| Перенести тільки background-open у поточний add-in | Малий diff; перевіряє головну гіпотезу без нового продукту | Збій усе ще відбувається в робочому Revit; немає process isolation | Найкращий наступний діагностичний крок |
| Власний MCP batch-worker за патернами RBP | Контрольована allowlist-політика, `ProgressChanged`, структуровані jobs, ізоляція процесу | Більший обсяг реалізації та інсталяції | Рекомендована цільова архітектура |
| Скопіювати RBP у `rvt-mcp` | Максимум готового коду | Сильне зчеплення з legacy IronPython/Win32, великий surface, GPL-3.0 obligations для похідного/розповсюджуваного коду | Не рекомендується |

## Рекомендація

Не вбудовувати весь RevitBatchProcessor у `rvt-mcp`. Спочатку виконати A/B
тест на копії проблемної моделі через RBP у Python/background режимі
(`OpenInUI=false`) і через мінімальний новий background-open шлях у нашому
add-in. Це розділить дві причини: помилка самого API-open та помилка саме
UI-активації.

Якщо background-open успішний, для файлового workflow реалізувати окремий MCP
batch job: preflight версії/backup, новий ізольований Revit-сеанс на файл,
`Application.OpenDocumentFile`, `Save/SaveAs`, `Close`, durable status і
`ProgressChanged`-watchdog. Додати Win32/UI Automation detector тільки як
другий канал modal detection, із allowlist та станом
`awaiting_user_decision` для всього невідомого.

RBP можна тимчасово підключити як зовнішній worker для порівняльних тестів або
термінових пакетних прогонів. Якщо його бінарник буде постачатися разом із
нашим продуктом або його GPL-код буде копіюватися, потрібна окрема перевірка
GPL-3.0 сумісності та обов'язків розповсюдження.

## Runtime-перевірка на проблемній моделі

2026-08-17 виконано A/B тест на бінарно ідентичній копії
`MCHN_AVR_A2_AR_RD_R19_260625.0001.rvt`:

- source SHA-256 перед тестом:
  `9F31AF870068D2EA8F91427CB0A9742619D02199EEC5F37D81F3AC2C69B4E22F`;
- source format: Revit 2019, 176 766 976 bytes, non-workshared;
- RBP v1.12.1 запущено з Revit 2025, Python task і `OpenInUI=false`;
- `per_file_timeout` не задано, тобто стандартне значення `0`;
- у journal повторився той самий `ArchiveException 105 ... LynxTracker`, але
  background `Application.OpenDocumentFile` не скасував операцію;
- open/upgrade тривав приблизно 15 хвилин 39 секунд;
- RBP обробив 23 upgrade warnings і
  `TaskDialog_Views_Related_To_Analytical_Changed`;
- task script успішно виконав `Document.Save()`, RBP закрив документ і завершив
  окремий Revit-процес із exit code 0;
- незалежний `BasicFileInfo.Extract` після завершення показав format Revit 2025;
- target: 190 660 608 bytes, SHA-256
  `173D4E73B36213FAFB0A7AA4D0F01816058635A6A7C32CD8334DDCC1A2263A7A`;
- RBP/Revit створив стандартну pre-save копію `.0001.rvt` розміром
  176 766 976 bytes;
- оригінальний source на `M:` залишився format Revit 2019 з початковими
  розміром і timestamp.

Перший bootstrap RBP виявив окрему проблему: RevitPythonShell завантажив
несумісний `IronPython.dll`, через що RBP зупинився з
`Microsoft.Scripting.SyntaxErrorException`. Це відповідає upstream issues
RBP #132 і #139. Для повторного сеансу manifest RevitPythonShell було
тимчасово вимкнено й відновлено після тесту. Цільовий batch-worker повинен
стартувати з контрольованим набором add-in, а не успадковувати весь
інтерактивний профіль Revit.

Runtime-доказ підтверджує гіпотезу: для цієї моделі background DB-open є
успішним, тоді як поточний MCP UI-open/activation path повертає
`Opening was canceled` після тієї самої внутрішньої archive warning.

## Ризики й відкриті питання

- `Application.OpenDocumentFile` може відтворити той самий внутрішній збій
  upgrade; лише тест на конкретній моделі дасть відповідь.
- Фоновий документ не підтримує команди, яким справді потрібні active view,
  selection або Dynamo UI; для них потрібен інший режим.
- Окремий Revit на файл повільніший на старті, але має передбачувані межі
  пам'яті та crash isolation.
- Windows UI Automation не гарантує доступ до всіх Autodesk/сторонніх вікон і
  потребує стабільних fingerprints, а не лише локалізованого тексту.
- RBP upstream підтримує Revit 2025/2026, але README зазначає, що первинний
  автор більше не забезпечує підтримку; це треба врахувати для залежності.
- Інші add-in можуть завантажити несумісні версії IronPython або спільних DLL
  раніше за batch add-in. Для production worker потрібен ізольований add-in
  profile або явна allowlist завантажуваних add-in.

## Джерела

- https://github.com/bvn-architecture/RevitBatchProcessor — README, можливості,
  режими сеансів, відомі обмеження і GPL-3.0, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtAddin2025/BatchRvtAddinApplication.cs — bootstrap через `ExternalEvent`, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/revit_process.py — запуск окремого `Revit.exe`, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/revit_script_util.py — background/UI open, error handling і close, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/revit_file_util.py — `OpenDocumentFile`, `OpenAndActivateDocument`, open options, save і close, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/batch_rvt_monitor_util.py — progress record, timeout-и, process monitor і dialog polling, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/revit_dialog_util.py — `DialogBoxShowing` і `OverrideResult`, перевірено 2026-08-17.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/revit_dialog_detection.py — Win32/UI Automation dialog detector, перевірено 2026-08-17.
- https://help.autodesk.com/view/RVT/2026/ENU/?guid=dcdca59a-635c-a6ca-8378-b1e6bb372101 — Autodesk `Application.OpenDocumentFile`: документ відкривається в пам'ять і не стає видимим, перевірено 2026-08-17.
- https://help.autodesk.com/cloudhelp/2024/PTB/Revit-API/files/Revit_API_Developers_Guide/Introduction/Application_and_Document/Revit_API_Revit_API_Developers_Guide_Introduction_Application_and_Document_Application_Functions_html.html — Autodesk UI document management і обмеження `OpenAndActivateDocument`, перевірено 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/a5b8870c-d2b8-d3e8-fa35-e9e2166d54f5.htm — Autodesk `DialogBoxShowing`, перевірено 2026-08-17.

## Історія змін

- 2026-08-17 — Первинне порівняння RBP з поточним MCP lifecycle на сценарії
  пакетного оновлення RVT до Revit 2025.
- 2026-08-17 — Додано успішний runtime-тест background-open/save/close на
  проблемній моделі та зафіксовано конфлікт RBP з RevitPythonShell.
