# ADR 0012: Task-owned test sessions and exclusive harness leases

Date: 2026-08-20

Status: Accepted locally for implementation

## Контекст

`role=test` відділяє тестовий Revit від інтерактивного, але не розрізняє дві
одночасні Codex-задачі. Попередній пошук лише за роком і роллю дозволяв одній
задачі підхопити відкритий test target іншої, відкрити в ньому власну fixture
та змішати runtime evidence обох сценаріїв.

## Рішення

Кожен test target отримує `owner_id`: SHA-256 fingerprint першого доступного
значення `RVT_MCP_SESSION_OWNER`, `CODEX_THREAD_ID` або `CODEX_SESSION_ID`.
Сирий ідентифікатор задачі не записується. Discovery schema v4 публікує
`owner_id` і `started_utc`.

`revit_ensure_session(role=test)` повторно використовує лише збіг року, ролі
та owner. Auto-detection, switch і stop не адресують чужі або legacy-unowned
test targets. Інтерактивні targets зберігають попередню поведінку.

Harness бере fail-fast OS-level lease для `owner_id + Revit year`, перевіряє
чистий список документів перед mutable scenario та під час cleanup закриває
лише точну copy-on-run. Revit process після run залишається запущеним.

## Альтернативи

- Один глобальний test Revit із чергою відхилено: він серіалізує незалежні
  задачі й залишає складний reset contract між власниками.
- Повторне використання будь-якого `role=test` відхилено через недетерміновану
  маршрутизацію та змішування моделей.
- Окремий transport або test-only MCP tools відхилено: чинний public session
  lifecycle достатній після додавання ownership enforcement.

## Наслідки

- Паралельні Codex-задачі одного року запускають різні Revit PID.
- Повторні runs однієї задачі використовують її стабільний target.
- Старі discovery v3 читаються, але test target без owner не можна автоматично
  вибрати; його потрібно закрити вручну.
- Відсутній owner context є контрольованою помилкою
  `TEST_SESSION_OWNER_REQUIRED`.
- Два одночасні harness runs одного owner і року не конкурують за модель:
  другий завершується `TARGET_LEASE_HELD`.
