# Design: rvt-mcp test harness і guided tool review

Статус: Gate 1 і Gate 2 погоджено користувачем

Дата: 2026-08-19

База: `testing/test-harness` від `fork/main` (`100e333`).

## Контракт

Harness має швидко доводити public MCP behavior на малих versioned fixtures,
не торкатися робочих моделей, залишати зрозумілий HTML/JSON/JUnit evidence і
давати користувачу окремий human approval gate для кожного tool.

Non-goals першої реалізації: cloud CI через APS, масове автоматичне схвалення
tools, production UI, commit/push/release і використання великої робочої
моделі як smoke fixture.

## Архітектура

`RvtMcp.TestHarness.Core` володіє schemas, catalog, recipes, hashing,
assertions, result model і report rendering. `RvtMcp.TestHarness.Cli` є
machine-readable entry point. `RvtMcp.FixtureGenerator` створює native
RVT/RFA в ізольованому Revit process. Public tool execution проходить через
офіційний MCP C# client; file scenarios використовують чинний durable
file-job lifecycle.

Tracked test definitions живуть у `tests/TestHarness/`. Generated native
files і raw runs живуть лише в `.zbt-dev/models`, `.zbt-dev/runs` і
`.zbt-dev/artifacts`.

Generator має один source-проєкт із runtime-сумісною target matrix:
Revit 2019–2020 — `net47`, 2021–2024 — `net48`, 2025–2026 —
`net8.0-windows`, 2027 — `net10.0-windows`. Початкове припущення про
`net47` для Revit 2021 скориговано, бо фактичний Revit 2021 API package
вимагає .NET Framework 4.8.

## Fixture lifecycle

Recipe задає logical fixture, supported versions, builder і expected
inventory. Cache key обчислюється з canonical recipe, builder version, Revit
year/build, locale і dependency hashes. Manifest та SHA-256 перевіряються до
reuse. Mutable scenario завжди отримує окрему copy-on-run; baseline hash
перевіряється після test.

Generated fixtures створюються lazy через `fixture ensure`. Legacy seeds
імпортуються локально або завантажуються з GitHub Release за tracked manifest.
Один seed на source year повторно використовується для всіх newer targets.

## Scenario і report lifecycle

Profiles: `contract`, `smoke`, `review`, `persistence`, `upgrade`,
`certification`. Scenario містить before/act/after calls, assertions, reset,
evidence і budgets. `review` залишає лише disposable copy відкритою для
користувача; наступна mutable review не починається до explicit reset.

Кожен run створює `result.json`, `junit.xml`, `index.html`, `evidence/` і
`work/`. Semantic assertions визначають pass/fail; screenshots є human
evidence.

## Tool review lifecycle

Catalog синхронізується з фактичним `tools/list` і звіряється з golden
snapshot. `review_status`, `decision`, `test_status`, `lifecycle` і
`provenance` є незалежними. Existing tools стартують як
`legacy_unreviewed`; нові не потрапляють до default surface до review.

Agent готує dossier і демонстрацію одного tool, але не реалізує product
change. Після всіх tools у Toolset користувач погоджує block change set.
Лише тоді дозволені improve/merge/replace/hide/deprecate/remove, після чого
змінені tools проходять повторний runtime review.

## File-job preflight

`preflight_level=standard|full` є additive public option, default
`standard`. `full` до source open виконує input/output validation, dynamic
code compilation і SaveAs canary. Workshared central зберігає чинний
спеціалізований preflight. Result отримує stage timeline для validation,
resolution, compilation, I/O, canary, open/upgrade, steps, save, reopen і
close.

## Rollout

1. Contracts, schemas, catalog і static reports.
2. Fixture cache/generator та seed import.
3. File-job preflight/stages.
4. Pilot на Revit 2025 і 2026.
5. Guided review за Toolset blocks.
6. Legacy upgrade matrix після імпорту seeds.
7. Certification лише після smoke/persistence/upgrade acceptance.

## Acceptance

- Другий `fixture ensure` не запускає Revit.
- Baseline hash ніколи не змінюється.
- Predictable compile/I/O failures стаються до source open.
- Pilot дає valid JSON/JUnit/HTML і повторювані semantic assertions.
- Кожен exposed tool має catalog entry; `stable` потребує user decision і
  runtime evidence.
- Жоден review/fixture scenario не використовує робочу, central або
  неідентифіковану модель.
