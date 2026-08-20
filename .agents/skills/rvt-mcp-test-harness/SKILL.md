---
name: rvt-mcp-test-harness
description: "Відтворюване тестування rvt-mcp через repo-local harness: каталог і schemas, generated/seeded RVT/RFA fixtures, content-addressed cache, contract/smoke/review/persistence/upgrade/certification scenarios, JSON/JUnit/HTML reports та runtime evidence. Використовувати, коли задача стосується fixture, test scenario, regression, pilot test, cache, seed import, test report або перевірки MCP tool у Revit. Не завантажувати для звичайного використання rvt-mcp у робочій моделі."
---

# rvt-mcp test harness

## Обов'язкові правила

1. Працюй через `tests/RvtMcp.TestHarness.Cli`; не створюй паралельний MCP transport і не додавай test-only MCP tools до production server.
2. Вважай `.zbt-dev/models/fixtures/` незмінним baseline cache. Відкриття, мутації, save та upgrade дозволені лише для copy у `.zbt-dev/runs/<run-id>/work/`.
3. Перед запуском прочитай [running.md](references/running.md). Для нового або зміненого scenario також прочитай [authoring.md](references/authoring.md).
4. `certification` і важкі моделі запускай лише після прямої вказівки користувача та успішних smoke/persistence/upgrade перевірок.
5. Для runtime використовуй тільки test Revit role і disposable fixtures. Не використовуй робочі, central, linked або сторонні моделі.
6. Pass/fail визначай semantic assertions. Screenshot є evidence для людини, а не автоматичним oracle.
7. Після failure збережи run directory, точний stage, команду повтору лише невдалого scenario і baseline-integrity result.
8. Не змінюй lifecycle або product decision tool лише через test pass.

## Маршрут

1. Виконай `catalog validate`.
2. Виконай `plan --scenario <id> --revit <year>` і перевір fixture resolution.
3. Якщо fixture відсутня, виконай `fixture ensure`; generated fixture відтвори generator-скриптом, seeded fixture імпортуй або отримай з release manifest.
4. Запусти найменший достатній profile.
5. Перевір `result.json`, `junit.xml`, `index.html`, `evidence/` і hash baseline.
6. Для змін harness-коду виконай unit/static tests до Revit runtime.

## Межі відповідальності

- Цей skill керує fixtures, scenarios, run і report.
- Human product review, dossier та рішення виконує `rvt-mcp-tool-review`.
- Зміни production tool після рішення виконують `develop-software-features` і `rvt-mcp-development`.

