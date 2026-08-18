# ADR 0009: Керований inactivity watchdog для Revit file jobs

Date: 2026-08-18

Status: Accepted locally for implementation

## Контекст

ADR 0006 запровадив 60-секундний sliding inactivity watchdog для ізольованих
file-job workers. Реальний Revit 2021 → 2025 upgrade показав штатну фазу
regeneration тривалістю понад 60 секунд без `ProgressChanged`: supervisor
класифікував її як stall і негайно завершив worker. Просте збільшення або
вимкнення timeout приховало б справжні зависання й поширило б ризик на інші
files/workers.

## Рішення

Зберегти `inactivity_timeout_seconds=60` як default soft threshold. На його
досягненні supervisor створює durable структурований warning для конкретної
worker/item attempt і дає 60 секунд decision grace. Без рішення hard deadline
настає через 60 секунд після warning, після чого worker завершується чинним
PID-scoped механізмом.

Додати `revit_extend_file_job_watchdog(job_id, warning_id,
extension_seconds, reason)`. `warning_id` є generation token конкретної
worker/item attempt. Extension задає абсолютний строк після `warning_utc`,
обмежений 1800 секундами. Один warning приймає не більше одного extension;
ідентичний повтор є idempotent, інший повтор відхиляється.

Supervisor залишається єдиним writer warning state. MCP-команда атомарно
створює окремий immutable extension request, який supervisor приймає або
відхиляє. Це уникає lost update між server і supervisor processes. Warning,
request, reason, deadlines і resolution зберігаються під durable job
directory та повертаються через `revit_get_file_job`.

Нова worker activity завершує warning як `activity_resumed`. Cancellation,
terminal state, worker exit, item mismatch і replacement інвалідовують
extension. Runtime extension не переходить на інший warning, item чи worker.
Watchdog expiry не requeue-ить claimed item і не змінює startup replacement
circuit breaker.

`inactivity_timeout_seconds` має range 30–300 і зберігається у `job.json`.
Відсутнє поле у legacy job десеріалізується зі значенням 60.

## Альтернативи

- Job-wide runtime timeout відхилено: він зачіпає паралельні workers і
  наступні files.
- Автоматичний unlimited grace для `opening`/`saving` відхилено: stale phase
  не доводить activity.
- Повторні additive extensions відхилено: вони можуть накопичити нескінченний
  deadline.
- Негайний kill на soft threshold відхилено: після warning агент не має часу
  застосувати керований контракт.

## Наслідки

- Public MCP schema адитивно змінюється й потребує golden snapshot update.
- Durable job directory отримує `watchdogs/` і `watchdog-requests/`.
- Максимальний silent interval за explicit extension становить 30 хвилин від
  warning, незалежно від кількості повторних викликів.
- Default job без extension завершує worker після 120 секунд тиші, але перший
  user-visible сигнал залишається на 60-й секунді.
- Stagger, licensing environment, worker pool і current-item no-retry semantics
  лишаються без змін та перевіряються regression tests/runtime smoke.
