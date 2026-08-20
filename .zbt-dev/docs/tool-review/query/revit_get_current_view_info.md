# Рев'ю інструмента: `revit_get_current_view_info`

## Статус

| Поле | Значення |
|---|---|
| Набір інструментів (`Toolset`) | Запити (`query`) |
| Походження (`Provenance`) | оригінальний проєкт (`upstream`) |
| Життєвий цикл (`Lifecycle`) | ще не переглянутий (`legacy_unreviewed`) |
| Статус рев'ю (`Review status`) | продемонстровано (`demonstrated`) |
| Статус тестування (`Test status`) | пройдено (`passed`) |
| Цільові версії (`Target Revit`) | `2025`, `2026` |
| Рішення (`Decision`) | очікується (`pending`) |

## Що робить інструмент

Read-only контекст активного виду для агента: назва й тип виду, пов'язаний рівень, масштаб, detail level і display style. Реальна задача — перед view-sensitive створенням, розміщенням або графічною операцією перевірити, у якому контексті зараз працює користувач, не змінюючи модель.

## Вхідні та вихідні дані

Вхідних параметрів немає: tool читає поточний активний документ і вид.

| Поле | Результат демонстрації | Значення |
|---|---|---|
| `viewId` | `1952` | Document-local Revit `ElementId` активного виду |
| `viewName` | `Harness Plan` | Назва активного виду |
| `viewType` | `EngineeringPlan` | Тип Revit view |
| `levelName` | `Harness Level 0` | Пов'язаний рівень; може бути `null` |
| `levelId` | `1951` | Document-local `ElementId` рівня; може бути `null` |
| `scale` | `100` | Масштаб 1:100 |
| `detailLevel` | `Coarse` | Рівень деталізації |
| `displayStyle` | `HLR` | Hidden Line |

### Технічний MCP-контракт

```json
{
  "tool": "revit_get_current_view_info",
  "input_schema": {
    "type": "object",
    "properties": {}
  },
  "output_schema": null,
  "annotations": {
    "title": null,
    "destructiveHint": null,
    "idempotentHint": true,
    "openWorldHint": null,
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

- Fixture: generated `minimal-project` з активним `Harness Plan`, Revit 2025/2026; baseline незмінний, демонстрація працює на copy-on-run.
- Позитивний сценарій: `revit-get-current-view-info-review`; у 2025 і 2026 повернув `Harness Plan`, `EngineeringPlan`, `Harness Level 0`, scale `100`, `Coarse`, `HLR`.
- Негативний сценарій: `revit-get-current-view-info-no-document-negative`; без документа повернув точне контрольоване повідомлення `Error: No document is open.`.
- Артефакти: відкрита test copy, structured result, HTML/JSON/JUnit report і screenshot активного виду.

## Перевірена поведінка

- повторний виклик повернув ідентичну structured response;
- документ залишився `is_modified=false`;
- baseline SHA-256 повторно перевірено й не змінився;
- Undo і dry-run не застосовуються, бо операція read-only;
- retry безпечний та idempotent;
- persistence не є частиною контракту, але tool успішно працював після save/close/reopen у pilot-сценарії документа;
- harness окремо перевіряє exact target, тому недоступний Revit не маскується під очікувану помилку без документа.

## Як це реалізовано в Revit

`GetCurrentViewHandler` читає `UIApplication.ActiveUIDocument.Document.ActiveView` і `View.GenLevel`; транзакція Revit не відкривається. Без документа або активного виду повертається failure.

### Обмеження Revit API та сумісності

- `GenLevel` закономірно `null` для 3D, sheet та частини інших view types;
- `viewType`, `detailLevel` і `displayStyle` — рядки з Revit enum, а не окремий стабілізований доменний контракт;
- фактичний `viewType=EngineeringPlan` не входить до скороченого переліку `FloorPlan/Section/3D/Sheet` у description, тому опис не є вичерпним;
- `viewId` — document-local Revit `ElementId`, а не глобально стабільний ідентифікатор; `UniqueId` не повертається;
- назва виду й рівня залежить від локалі та користувацького іменування;
- відповідь не містить document identity, `UniqueId`, template/discipline або повного visibility state;
- MCP `output_schema` відсутня, а failure зараз транспортується як текст `Error: ...` без machine-readable `error_code`.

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

- додати явний `output_schema` та structured content;
- повертати стабільний machine-readable `error_code`, а не лише текст `Error: ...`;
- уточнити description: фактичний `viewType` може бути `EngineeringPlan`, а перелік типів зараз невичерпний;
- пояснити document-local семантику `viewId`/`levelId` і за потреби додати `UniqueId` та document identity;
- формалізувати nullable `levelName`/`levelId` для 3D, sheets та інших view types;
- узгодити casing полів із загальним API.

## Оцінка за критеріями рев'ю

| Критерій | Стан | Підтвердження |
|---|---|---|
| Користувацька цінність (`user_value`) | good | Дає дешевий і зрозумілий precondition перед view-sensitive діями. |
| Гранулярність і композиція (`granularity`) | good | Одна read-only задача, мала відповідь, легко компонується. |
| Дублювання (`duplication`) | good | Точного дубліката немає; сусідні tools мають інші jobs-to-be-done. |
| Назва й опис (`naming_description`) | issue | Назва передбачувана, але description подає невичерпний перелік view types і не пояснює document-local семантику `viewId`. |
| Точність вибору агентом (`tool_selection`) | good | Positive/negative prompts достатньо розділяють query, visibility та screenshot. |
| Схеми даних (`schemas`) | issue | Input фактично порожній, але output schema відсутня; nullable level та enum values не зафіксовані. |
| Структуровані помилки (`structured_errors`) | issue | Контрольована людська помилка є, але немає стабільного `error_code`/structured content. |
| Ризики й побічні ефекти (`risk_semantics`) | good | Read-only/idempotent annotations відповідають реалізації; side effects відсутні. |
| Undo і повторний запуск (`undo_retry`) | good | Retry безпечний; Undo/dry-run не застосовуються. |
| Revit API і транзакції (`revit_transactions`) | good | Лише читання API, транзакція не потрібна й не створюється. |
| Сумісність (`compatibility`) | issue | Runtime 2025/2026 пройдено, але nullability й Revit enum strings не формалізовані для всіх view types/версій/локалей. |
| Швидкодія й context cost (`performance_context`) | good | Runtime 2025/2026 вкладається в бюджет 5 секунд, відповідь компактна. |
| Доцільність у default toolset (`default_surface`) | good | Базовий контекстний query виправданий у default toolset. |

## Рекомендація

Кандидат на `keep`. Перед lifecycle `stable` варто уточнити description, додати явний output schema/structured content, nullable contract для level, стабільні error codes, `UniqueId`/document identity за потреби та узгодити casing полів із загальним API. Не зливати з visibility або screenshot tools.

## Рішення користувача

Очікується. Автоматичний pass і рекомендація агента рішення не встановлюють.

## Технічні докази запуску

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
- Рекомендація агента: keep як базовий read-only context tool; improve output schema, structured error codes і casing до stable
- Рішення користувача: очікується.
<!-- runtime-evidence:end -->
