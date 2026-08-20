# ADR 0010: Scenario-driven test harness і fixture cache

Date: 2026-08-19

Status: Accepted locally for implementation

## Контекст

Поточні xUnit tests не запускають Revit, а ручні file-job перевірки часто
використовують великі моделі. Predictable failure наприкінці save змушує
повторювати дорогий upgrade. Native RVT/RFA versioned і не можуть бути
надійно створені поза відповідним Revit.

## Рішення

Створити scenario-driven harness, який викликає чинний public MCP server,
повторно використовує test sessions і file-job workers та формує
JSON/JUnit/HTML evidence. Fixture recipes і schemas відстежуються Git;
native models живуть у content-addressed `.zbt-dev` cache. Mutable tests
працюють лише з copy-on-run.

Generated fixtures створюються lazy окремим portable Revit add-in. Legacy
source-year seeds зберігаються як GitHub Release assets і імпортуються з
SHA-256 verification. Звичайний build не запускає Revit.

File jobs отримують backward-compatible `preflight_level`; full mode
компілює dynamic steps і виконує SaveAs canary до відкриття source. Result
містить stage timeline.

## Альтернативи

- RevitTestFramework відхилено як foundation через застарілий documented
  version shape і відсутність rvt-mcp lifecycle coverage.
- ricaun.RevitTest відхилено як foundation через закритий core і API-level
  focus.
- APS Automation API відкладено через cloud/auth/cost boundary.
- Versioned RVT у Git відхилено через size, binary diff і maintenance.

## Наслідки

- Додаються Core/CLI/generator test projects і tracked schemas/catalog.
- `.zbt-dev` залишається boundary для binaries, runs і artifacts.
- Public file-job schema змінюється additive; golden snapshot треба оновити.
- Runtime acceptance вимагає встановленого Revit, але static tests ні.
- Portable generator може потребувати одноразового ручного trust approval.
