# Дослідження Revit test harness і рев’ю MCP tools

Оновлено: 2026-08-19

## Мета і межі

Потрібен локальний, відтворюваний harness для `rvt-mcp`, який перевіряє не
лише Revit API handlers, а повний public MCP contract, session/file-job
lifecycle, save/reopen, upgrade та доказове ручне рев’ю кожного tool. Базові
RVT/RFA мають бути малими, immutable і відтворюватися для встановленої версії
Revit; важкі робочі моделі не можуть бути default test data.

Додаткові обмеження: Windows/Revit 2019–2027 для fixture generation,
production support Revit 2022–2027, відсутність cloud dependency у local
smoke, human approval для lifecycle-рішень public tools і збереження чинного
Revit Undo/file-job safety contract.

## Критерії оцінювання

- перевірка public MCP surface, а не лише внутрішнього C# API;
- multi-version Revit і legacy upgrade seeds;
- copy-on-run та baseline integrity;
- machine-readable JSON/JUnit і наочний HTML/evidence;
- reuse чинних session, dispatcher і file-job paths;
- ліцензія, прозорість реалізації та довгострокова підтримка;
- відсутність нового cloud/vendor dependency для локального циклу.

## Пошукове покриття

Перевірено локальні `RvtMcp.Server`, `CommandDispatcher`, file-job supervisor,
batch worker, ToolBaker compiler, xUnit tests і golden `tools/list`. У
зовнішньому просторі перевірено RevitTestFramework, ricaun.RevitTest,
Autodesk Automation API та чинні MCP tool/schema/security рекомендації.

Перший landscape pass виділив три класи: готовий desktop Revit test runner,
cloud Revit engine і custom scenario runner поверх наявної rvt-mcp
інфраструктури. До глибокого порівняння були зафіксовані гіпотези:

1. адаптувати RevitTestFramework;
2. використати ricaun.RevitTest для runtime tests;
3. винести все в Autodesk Automation API;
4. створити вузький hybrid harness поверх чинних MCP/file-job paths.

## Порівняння рішень

| Рішення | Стан і актуальність | Ліцензія | Переваги | Обмеження | Відповідність |
|---|---|---|---|---|---|
| DynamoDS/RevitTestFramework | README описує journal runner, GUI/console, continuous/group-by-model і NUnit XML; документована матриця зосереджена на Revit 2017–2019 | MIT | Перевірені патерни запуску, timeout, grouping і CI output | Не покриває rvt-mcp MCP/file-job semantics; старий framework/runtime shape | Використати як джерело патернів, не dependency |
| ricaun.RevitTest | Multi-version NUnit adapter, запускає/закриває Revit і підтримує `dotnet test` | Samples MIT; README прямо каже, що сам framework не open-source | Зручний API-level developer workflow | Непрозора core implementation; не перевіряє public MCP transport і durable jobs | Можливий додатковий низькорівневий runner, не foundation |
| Autodesk Automation API | Офіційний cloud Revit engine для batch processing і add-ins | Комерційний Autodesk service | Масштабування, headless cloud execution, майбутній CI backend | Auth, upload, cost, cloud data boundary; не дає локального human-visible Revit review | Відкласти як optional backend |
| Custom hybrid поверх rvt-mcp | Використовує чинні SDK, dispatcher, test sessions і file jobs | Ліцензія поточного проєкту | Перевіряє реальний public path, мінімум дублювання, локальний HTML/evidence, контроль fixture/cache | Потрібно реалізувати contracts, generator і reports | Рекомендований варіант |

## Корисні архітектурні підходи

- Continuous session і grouping за fixture з RTF скорочують startup cost.
- NUnit/JUnit-compatible output потрібен поряд із human HTML.
- API-level tests корисні, але не замінюють end-to-end public MCP tests.
- MCP tools мають мати валідні input/output schemas, structured results,
  actionable execution errors і deterministic safety controls; annotations є
  hints, не enforcement.
- Long-running upgrade перевіряється малою seed-моделлю до certification на
  реальному великому файлі.
- Fixture recipes і manifests зберігаються в Git, native RVT/RFA — у
  content-addressed cache або release asset.

## Рекомендація

Реалізувати custom hybrid harness. Harness не створює паралельний Revit
command path: MCP calls проходять через чинний server/dispatcher, інтерактивні
тести — через `role=test`, автономні file scenarios — через file-job workers.
Portable fixture generator є окремим мінімальним add-in, бо production plugin
не підтримує Revit 2019–2021.

Автоматичний test pass не змінює lifecycle public tool. Для кожного exposed
tool створюється dossier, runtime evidence і окреме user decision; реалізація
merge/replace/deprecate/remove починається лише після завершення логічного
review block.

## Вплив на прототип

- додати Core/CLI/generator projects і schemas;
- розширити file jobs additive `preflight_level` і `stages`;
- додати fixture registry/cache, seed import і reports;
- створити project skills для harness і human tool review;
- синхронізувати catalog з фактичним `tools/list`, а golden snapshot
  використовувати як drift detector.

## Ризики й відкриті питання

- Перше завантаження unsigned fixture generator може вимагати ручного
  `Always Load`; автоматичний UI click заборонений.
- Revit 2019–2021 можна перевірити лише на іншій машині користувача.
- Публікація seed bundle у GitHub Release потребує окремого дозволу й чинної
  `gh` authentication.
- MCP 2026-07-28 є breaking protocol revision; його повна міграція не входить
  у harness change і має оцінюватися окремо, тоді як tool review rubric уже
  враховує full JSON Schema 2020-12 і deprecation discipline.

## Джерела

- https://github.com/DynamoDS/RevitTestFramework — README, license і runner
  capabilities; перевірено 2026-08-19.
- https://github.com/ricaun-io/RevitTest — README, architecture, FAQ і license;
  перевірено 2026-08-19.
- https://forge.autodesk.com/developer/overview/automation-api — офіційний
  Autodesk Automation API overview; перевірено 2026-08-19.
- https://modelcontextprotocol.io/specification/2025-11-25/server/tools — MCP
  tools, schemas, structured content, errors і security; перевірено 2026-08-19.
- https://blog.modelcontextprotocol.io/posts/2026-07-28/ — current protocol
  release і SDK status; перевірено 2026-08-19.
- https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Introduction/Add_In_Integration/Revit_API_Revit_API_Developers_Guide_Introduction_Add_In_Integration_Attributes_html.html —
  Revit transaction modes; перевірено 2026-08-19.

## Історія змін

- 2026-08-19 — первинне дослідження, порівняння і рекомендація.
