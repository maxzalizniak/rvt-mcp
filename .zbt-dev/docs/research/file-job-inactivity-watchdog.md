# Керований inactivity watchdog для автономних Revit file jobs

Оновлено: 2026-08-18

## Мета і межі

Потрібно зберегти раннє виявлення відсутності активності через 60 секунд,
але не завершувати ізольований Revit worker негайно, коли штатний
upgrade/regeneration/save тимчасово не генерує `ProgressChanged`. Агент має
побачити структуроване попередження й отримати обмежений, аудований контракт
для продовження лише поточної worker/file-спроби. Справжнє зависання,
скасування, replacement і startup circuit breaker не повинні маскуватися.

Цільова платформа — наявний durable file-job supervisor у персональному форку
`rvt-mcp`; нові зовнішні бібліотеки або сервіси не розглядаються як необхідна
залежність.

## Критерії оцінювання

- default warning threshold 60 секунд і backward-compatible deserialization;
- помітний структурований warning у `revit_get_file_job`;
- runtime update для вже запущеного job;
- вузький scope, захист від stale/racing update і абсолютна верхня межа;
- durable audit trail та відновлення supervisor після restart;
- чітка взаємодія з cancellation, worker replacement і terminal state;
- відсутність нескінченних повторних продовжень або replacement retries;
- можливість unit/integration/runtime перевірки без Revit UI automation.

## Пошукове покриття

Перший прохід без ранжування виявив такі класи рішень:

1. Sliding heartbeat/lease, яку поновлює лише фактична активність worker.
2. Heartbeat timeout разом з окремим абсолютним hard timeout.
3. Job-wide runtime зміна inactivity threshold.
4. Warning-scoped операторське продовження конкретної worker/file-спроби.
5. Вимкнений або дуже великий per-file timeout, як у типових RBP-сценаріях.

Після першого проходу сформовано чотири власні гіпотези:

1. Просте збільшення job-wide timeout може непомітно поширитися на наступні
   файли й маскувати нове зависання.
2. Автоматично вважати фази `opening`, `saving` чи `progress` безпечними не
   можна: stale state не доводить, що Revit продовжує працювати.
3. Найбезпечніший runtime контракт має адресувати унікальний warning поточної
   item attempt, а не весь job або PID без generation token.
4. Одноразове продовження з абсолютним cap від моменту warning не накопичує
   необмежений час і природно інвалідовується activity/cancel/replacement.

Другий прохід порівняв локальну реалізацію, RevitBatchProcessor, AWS Step
Functions, Temporal і Kubernetes Lease API.

## Порівняння рішень

| Рішення | Стан і актуальність | Ліцензія | Переваги | Обмеження | Відповідність |
|---|---|---|---|---|---|
| Поточний `rvt-mcp` sliding inactivity watchdog | Локальний код форка, 2026-08-18 | Ліцензія репозиторію | Уже використовує durable worker state і реальний `ProgressChanged` | Рівно на 60-й секунді пише text marker і вбиває worker; немає warning/grace/update | Часткова основа |
| RevitBatchProcessor `per_file_timeout` | Upstream RBP v1.12.x досліджено 2026-08-17 | GPL-3.0 | Практично перевірений ізольований Revit lifecycle; timeout може бути вимкнений | Фіксований per-file timeout не дає MCP warning/керованого bounded extension; GPL-код не слід копіювати | Архітектурний досвід, не dependency |
| AWS Step Functions heartbeat + `TimeoutSeconds` | Чинна офіційна документація, перевірено 2026-08-18 | Managed service, не dependency | Чітко розділяє heartbeat threshold і абсолютний maximum duration; heartbeat не обходить hard cap | Статичний task-level cap; немає потрібного warning-scoped локального update | Корисний invariant hard cap |
| Temporal Activity heartbeat | Чинні docs/API, перевірено 2026-08-18 | MIT для open-source компонентів; не dependency | Heartbeat timeout прив'язаний до конкретної activity attempt; details durable, cancellation доставляється через heartbeat | Повноцінний workflow engine непропорційний задачі; retry semantics ширші за file-job v1 | Корисний attempt identity і durable details |
| Kubernetes Lease | Coordination API v1, перевірено 2026-08-18 | Apache-2.0; не dependency | `renewTime` + `leaseDurationSeconds` формалізують bounded lease й identity holder | Leader-election scope не відповідає file job; немає user warning contract | Корисна lease-модель |
| Job-wide runtime timeout | Власний локальний варіант | N/A | Найменше нових DTO/файлів | Зміна діє на паралельні workers і наступні items; слабкий audit і race зі scale/replacement | Відхилити |
| Warning-scoped one-shot bounded extension | Власна адаптація перевірених lease/task patterns | N/A | Найвужчий scope; warning ID є generation token; cap і one-shot не дають нескінченно маскувати stall | Потрібен новий durable watchdog state та MCP tool | Рекомендовано |

## Корисні архітектурні підходи

- Розділяти soft inactivity threshold, decision grace і hard deadline.
- Адресувати update стабільним attempt/warning ID, а не лише job або PID.
- Відраховувати максимальне продовження від `warning_utc`, а не від часу
  кожного запиту; повторні виклики тоді не накопичують нескінченний строк.
- Зберігати warning, extension request, reason, actor-facing timestamps і
  resolution у durable state; worker heartbeat залишається окремим джерелом
  фактичної активності.
- Будь-який новий activity event завершує warning як `activity_resumed` і
  повертає policy до базового threshold для наступного silence interval.
- Cancellation, terminal job, worker exit або mismatch item attempt мають
  переважати над extension і робити його невалідним.

## Рекомендація

Адаптувати наявний supervisor, не додавати dependency. На 60-й секунді
створювати durable warning для конкретної worker/item attempt і починати
коротке default decision grace. Додати окремий MCP tool, який один раз приймає
`job_id`, `warning_id`, bounded extension і обов'язкову причину. Supervisor
застосовує extension лише до того самого активного warning; hard deadline не
може вийти за абсолютний cap від `warning_utc`.

Job-wide threshold залишається стартовою політикою й durable параметром із
default 60. Runtime extension не переноситься на наступний warning, file або
replacement worker. Це поєднує раннє сповіщення з вузьким ручним рішенням і не
перетворює heartbeat на безмежне очікування.

## Вплив на прототип

- Додати pure watchdog policy/state DTO, щоб unit-тести не залежали від Revit.
- Розширити `job.json` backward-compatible параметром базового threshold.
- Додати окремий durable watchdog state/audit store, який читає
  `revit_get_file_job`.
- Додати warning-scoped update tool і schema snapshot.
- Замінити прямий `> 60s => Kill` у `BatchSupervisor` на policy evaluation.
- Не змінювати `BatchWorkerHost` lifecycle, крім додавання стабільного
  `item_id` до worker status за потреби attempt correlation.
- Зберегти чинний startup circuit breaker; watchdog failure не requeue-ить
  поточний item і не створює replacement retry цього самого файла.

## Ризики й відкриті питання

- Значення decision grace, min/max threshold і absolute extension cap є
  продуктовими параметрами design gate, а не висновком зовнішнього джерела.
- Треба атомарно розвести single-writer supervisor state і MCP extension
  request, щоб уникнути lost update між процесами.
- Потрібно явно визначити, чи один warning допускає рівно один update, чи
  idempotent повтор того самого payload; рекомендація — один accepted update,
  однаковий повтор повертає чинний результат, інший повтор відхиляється.
- Runtime acceptance має підтвердити, що warning з'являється під час реальної
  silent regeneration, а extension переживає supervisor polling і не змінює
  stagger/licensing behavior.

## Джерела

- https://docs.aws.amazon.com/step-functions/latest/apireference/API_SendTaskHeartbeat.html — AWS `SendTaskHeartbeat`, API reference, перевірено 2026-08-18.
- https://docs.aws.amazon.com/step-functions/latest/dg/state-task.html — AWS Task state timeouts і heartbeat semantics, офіційна документація, перевірено 2026-08-18.
- https://github.com/temporalio/api/blob/main/temporal/api/workflowservice/v1/service.proto — Temporal heartbeat API, durable details і cancellation response, первинний API source, перевірено 2026-08-18.
- https://github.com/temporalio/documentation/blob/main/docs/encyclopedia/activities/activity-execution.mdx — Temporal Activity attempt, timeout і cancellation semantics, офіційна документація, перевірено 2026-08-18.
- https://kubernetes.io/docs/reference/kubernetes-api/coordination/lease-v1/ — Kubernetes Lease `renewTime` і `leaseDurationSeconds`, API reference, перевірено 2026-08-18.
- https://github.com/bvn-architecture/RevitBatchProcessor/blob/master/BatchRvtUtil/Scripts/batch_rvt_monitor_util.py — RBP process monitor і per-file timeout, upstream source, перевірено повторно 2026-08-18.
- `.zbt-dev/docs/research/revit-batch-file-processing.md` — локальний відтворюваний RBP/runtime research, 2026-08-17.
- `src/server/BatchSupervisor.cs`, `src/server/FileJobManager.cs`, `src/shared/Batch/BatchWorkerHost.cs` — локальна реалізація durable file jobs, перевірено 2026-08-18.

## Історія змін

- 2026-08-18 — Первинне двопрохідне дослідження для керованого inactivity
  watchdog автономних Revit file jobs.
