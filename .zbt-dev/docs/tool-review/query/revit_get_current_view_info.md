# Рев'ю інструмента: `revit_get_current_view_info`

## Статус

| Поле | Значення |
|---|---|
| Набір інструментів (`Toolset`) | Запити (`query`) |
| Походження (`Provenance`) | змінено у форку (`modified_in_fork`) |
| Життєвий цикл (`Lifecycle`) | ще не переглянутий (`legacy_unreviewed`) |
| Статус рев'ю (`Review status`) | перевірено після змін (`verified`) |
| Статус тестування (`Test status`) | пройдено (`passed`) |
| Цільові версії (`Target Revit`) | `2025`, `2026` |
| Рішення (`Decision`) | покращити (`improve`) |

## Що робить інструмент

Read-only контекст активного виду для агента: назва й тип виду, пов'язаний рівень, масштаб, detail level і display style. Реальна задача — перед view-sensitive створенням, розміщенням або графічною операцією перевірити, у якому контексті зараз працює користувач, не змінюючи модель.

## Вхідні та вихідні дані

Вхідних параметрів немає: tool читає поточний активний документ і вид.

| Поле | Результат демонстрації | Значення |
|---|---|---|
| `viewId` | `1952` | Document-local Revit `ElementId` активного виду |
| `viewUniqueId` | runtime value | Стабільніша ідентичність виду в межах життєвого циклу документа |
| `viewName` | `Harness Plan` | Назва активного виду |
| `viewType` | `EngineeringPlan` | Тип Revit view |
| `levelName` | `Harness Level 0` | Пов'язаний рівень; може бути `null` |
| `levelId` | `1951` | Document-local `ElementId` рівня; може бути `null` |
| `scale` | `100` | Масштаб 1:100 |
| `detailLevel` | `Coarse` | Рівень деталізації |
| `displayStyle` | `HLR` | Hidden Line |
| `documentTitle` | `minimal-project` | Назва активного документа без розкриття `documentPath` |

### Технічний MCP-контракт

```json
{
  "tool": "revit_get_current_view_info",
  "input_schema": {
    "type": "object",
    "properties": {}
  },
  "output_schema": {
    "type": "object",
    "properties": {
      "viewId": { "type": "integer" },
      "viewUniqueId": { "type": "string" },
      "viewName": { "type": "string" },
      "viewType": { "type": "string" },
      "levelName": { "type": ["string", "null"] },
      "levelId": { "type": ["integer", "null"] },
      "scale": { "type": "integer" },
      "detailLevel": { "type": "string" },
      "displayStyle": { "type": "string" },
      "documentTitle": { "type": "string" }
    },
    "required": [
      "viewId", "viewUniqueId", "viewName", "viewType", "levelName",
      "levelId", "scale", "detailLevel", "displayStyle", "documentTitle"
    ]
  },
  "annotations": {
    "title": "Get Current Revit View Information",
    "destructiveHint": false,
    "idempotentHint": true,
    "openWorldHint": false,
    "readOnlyHint": true
  }
}
```

## Коли агент має його вибирати

- «Який зараз активний вид, його рівень і масштаб?»
- «Перед створенням елементів перевір контекст активного виду».
- «На якому рівні відкритий поточний план?»

### Коли агент не має його вибирати

- для пошуку елементів — потрібен `revit_ai_element_filter`;
- для повного visibility/graphics state — `revit_get_view_visibility`;
- для знімка виду — `revit_capture_view_image`;
- для створення або активації виду;
- для отримання каталогу всіх видів проєкту.

## Демонстрація на тестовій моделі

- Fixture: generated `minimal-project` з `Harness Plan` і `Harness 3D`; baseline cache незмінний, кожен запуск працює на copy-on-run.
- Позитивний сценарій: `revit-get-current-view-info-review` перевіряє structured/JSON response на `Harness Plan`, повторний idempotent call, nullable level identity на `Harness 3D`, `is_modified=false`, baseline hash і бюджет 5 секунд.
- Негативний сценарій: `revit-get-current-view-info-no-document-negative` очікує MCP `isError=true`, `NO_DOCUMENT_OPEN`, JSON fallback і відсутній `structuredContent`.
- Новий runtime evidence для зміненого контракту отримано окремо у Revit 2025 і 2026 та явно прийнято користувачем.

## Перевірена поведінка

- unit tests перевіряють typed deserialization, nullable level identity, contract mismatch, error mapping і стабільні handler codes;
- protocol tests перевіряють exact `outputSchema`, annotations, узгоджені JSON `TextContent`/`structuredContent` та error response без `structuredContent`;
- повторний runtime-виклик, `Harness 3D`, `is_modified=false`, baseline SHA-256 і timing залишаються acceptance gates для Revit 2025/2026;
- Undo і dry-run не застосовуються, бо операція read-only;
- retry безпечний та idempotent;
- persistence не є частиною контракту, але tool успішно працював після save/close/reopen у pilot-сценарії документа;
- harness окремо перевіряє exact target, тому недоступний Revit не маскується під очікувану помилку без документа.

## Як це реалізовано в Revit

`GetCurrentViewHandler` читає `UIApplication.ActiveUIDocument.Document.ActiveView`, `View.GenLevel`, `View.UniqueId` і `Document.Title`; транзакція Revit не відкривається. Без документа повертається `NO_DOCUMENT_OPEN`, без активного виду — `NO_ACTIVE_VIEW`. Server wrapper використовує integrated `StructuredToolAdapter`/`StructuredToolResultGateway` з SDK `ModelContextProtocol` 1.1.0.

### Обмеження Revit API та сумісності

- `GenLevel` закономірно `null` для 3D, sheet та частини інших view types;
- `viewType`, `detailLevel` і `displayStyle` — рядки з Revit enum, а не окремий стабілізований доменний контракт;
- фактичний `viewType=EngineeringPlan` не входить до скороченого переліку `FloorPlan/Section/3D/Sheet` у description, тому опис не є вичерпним;
- `viewId` і `levelId` — document-local Revit `ElementId`, а не глобально стабільні ідентифікатори; для виду додано `viewUniqueId`;
- назва виду й рівня залежить від локалі та користувацького іменування;
- відповідь навмисно містить лише `documentTitle`, але не `documentPath`; template/discipline і повний visibility state лишаються поза scope;
- legacy рядок `Error: ...` навмисно замінено MCP error result з JSON `error_code`/`message`.

## Дублікати та альтернативи

Точного дубліката серед 242 exposed tools немає. Найближчі інструменти розв'язують інші задачі: `revit_get_view_visibility` дає глибокий visibility/graphics state, а `revit_capture_view_image` створює візуальний evidence. Злиття з ними погіршило б гранулярність і збільшило context cost простого precondition-запиту.

## Що добре

- дає агенту реальний precondition перед view-sensitive діями;
- виконує одну компактну read-only задачу й добре компонується;
- не має точного дубліката;
- retry безпечний, транзакція й Undo не потрібні;
- швидкий і має невелику structured response;
- виправданий у default toolset.

## Що варто покращити

Погоджений change set реалізує попередні contract issues без redesign foundation: явний `outputSchema`, structured content, stable errors, nullable level identity, повний опис enum/document-local semantics, `viewUniqueId`, `documentTitle` і annotations. Подальше розширення полями template/discipline/visibility не входить у цю задачу.

## Оцінка за критеріями рев'ю

| Критерій | Стан | Підтвердження |
|---|---|---|
| Користувацька цінність (`user_value`) | good | Дає дешевий і зрозумілий precondition перед view-sensitive діями. |
| Гранулярність і композиція (`granularity`) | good | Одна read-only задача, мала відповідь, легко компонується. |
| Дублювання (`duplication`) | good | Точного дубліката немає; сусідні tools мають інші jobs-to-be-done. |
| Назва й опис (`naming_description`) | good | Description пояснює фактичний Revit enum string, `EngineeringPlan` і document-local IDs. |
| Точність вибору агентом (`tool_selection`) | good | Positive/negative prompts достатньо розділяють query, visibility та screenshot. |
| Схеми даних (`schemas`) | good | Порожній input і exact 10-field output schema, включно з nullable level identity. |
| Структуровані помилки (`structured_errors`) | good | Success має тотожні structured/JSON представлення; failure має `isError`, stable code і не має `structuredContent`. |
| Ризики й побічні ефекти (`risk_semantics`) | good | Read-only/idempotent annotations відповідають реалізації; side effects відсутні. |
| Undo і повторний запуск (`undo_retry`) | good | Retry безпечний; Undo/dry-run не застосовуються. |
| Revit API і транзакції (`revit_transactions`) | good | Лише читання API, транзакція не потрібна й не створюється. |
| Сумісність (`compatibility`) | good | Контракт не обмежує enum values і формалізує nullable level для 3D та інших level-less views; runtime 2025/2026 є acceptance gate. |
| Швидкодія й context cost (`performance_context`) | good | Runtime 2025/2026 вкладається в бюджет 5 секунд, відповідь компактна. |
| Доцільність у default toolset (`default_surface`) | good | Базовий контекстний query виправданий у default toolset. |

## Рекомендація

Залишити у default `query` toolset і прийняти реалізований structured contract. Не зливати з visibility або screenshot tools; інші wrappers і shared foundation не мігрувати в цій задачі.

## Рішення користувача

Користувач явно обрав `improve`, підтвердив увесь block-level change set і прийняв runtime acceptance у Revit 2025 та 2026. Рішення лишається `improve`; після явного приймання встановлено `verified`.

## Технічні докази запуску

### Попередня baseline-демонстрація до `improve`

<!-- runtime-evidence:start -->
- Run: `20260819-130114508-revit-get-current-view-info-review`
- Result: `passed`
- Revit: `2025`; fixture build: `25.4.41.14`
- Fixture SHA-256: `b8538e0eefc8597b1161157b0deea55c12e62ed3d34e0832d96d2bdb51378b26`
- Report: `D:\Git\revit-agent\.zbt-dev\runs\20260819-130114508-revit-get-current-view-info-review\index.html`
- Evidence: `work/minimal-project.rvt`
- Repeat call: ідентична structured response; document лишився `is_modified=false`.
- Negative run: `20260819-130100099-revit-get-current-view-info-no-document-negative`, точний error `No document is open.`.
- Screenshot: `C:\Users\Максим\AppData\Local\RvtMcp\captures\capture-20260819-160149-ad8ae4d4 - Structural Plan - Harness Plan.png`
- Рекомендація агента на baseline: keep з contract improvements.
- Цей evidence не підтверджує новий structured contract.
<!-- runtime-evidence:end -->

### Runtime acceptance зміненого контракту

Repo-local harness пройшов у generated copies для Revit 2025 і 2026. Користувач явно прийняв наведені runtime results; рішення лишається `improve`, статус рев'ю встановлено `verified`.

#### Revit 2025

- Positive run: `20260820-144257080-revit-get-current-view-info-review`; target `2025:26016`; result `passed`.
- Fixture build `25.4.41.14`; baseline SHA-256 `b8538e0eefc8597b1161157b0deea55c12e62ed3d34e0832d96d2bdb51378b26`; baseline integrity `passed`.
- `Harness Plan`: `viewType=EngineeringPlan`, `levelName=Harness Level 0`, `levelId=1951`; calls `1147 ms` і `20 ms`; повторний результат ідентичний.
- `Harness 3D`: `levelName=null`, `levelId=null`; call `385 ms`.
- Generated copy лишилася `is_modified=false` і була закрита без збереження.
- Negative run: `20260820-144322492-revit-get-current-view-info-no-document-negative`; call `15 ms`; `isError=true`, `error_code=NO_DOCUMENT_OPEN`, `structuredContent=null`.

#### Revit 2026

- Positive run: `20260820-145045364-revit-get-current-view-info-review`; target `2026:36308`; result `passed`.
- Fixture build `26.4.0.32`; baseline SHA-256 `69f2c01517758c8729c208ec546e312199072b3ab8ff611f1a4491714baedd98`; baseline integrity `passed`.
- `Harness Plan`: `viewType=EngineeringPlan`, `levelName=Harness Level 0`, `levelId=1959`; calls `1749 ms` і `100 ms`; повторний результат ідентичний.
- `Harness 3D`: `levelName=null`, `levelId=null`; call `443 ms`.
- Generated copy лишилася `is_modified=false` і була закрита без збереження.
- Negative run: `20260820-145110175-revit-get-current-view-info-no-document-negative`; call `18 ms`; `isError=true`, `error_code=NO_DOCUMENT_OPEN`, `structuredContent=null`.

Перший Revit 2026 run `20260820-144432061-revit-get-current-view-info-review` аварійно завершив Revit у допоміжному `revit_activate_view` після двох успішних contract calls (`1754 ms`, `47 ms`). Journal/WER зафіксували CLR exception `0xe0434352`, недоступний RSN recent path і conflict RevitPythonShell `RevitAPI 26.0.4.0` проти `26.4.0.0`. Чистий повторний test target пройшов повністю; аварію не приписано `revit_get_current_view_info`, але її збережено як environment risk.
