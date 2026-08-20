# ADR 0010: Типізовані structured tool results без зміни MCP SDK

## Статус

Прийнято.

## Контекст

`ModelContextProtocol` 1.1.0 генерує коректний `outputSchema` для типізованого
return type, але tool, що повертає `CallToolResult` для повного контролю над
`isError`, отримує schema самого protocol envelope. Помилковий object не можна
поміщати у `structuredContent`, бо він порушує success schema.

## Рішення

Спільний generic gateway десеріалізує Revit JSON у DTO і формує
`CallToolResult`: success містить семантично однакові `structuredContent` та
JSON `TextContent`; failure містить лише JSON `TextContent` форми
`error_code`/`message`, `isError=true` і не має `structuredContent`.

Мінімальний adapter залишає SDK-виклик та input binding без змін, але бере
`outputSchema` з окремого SDK-generated typed schema probe. SDK і наявні
wrappers не змінюються.

## Наслідки

Нові або явно мігровані tools реєструються через adapter. Старі wrappers
зберігають чинну поведінку. Plugin `error_code` проходить без заміни;
transport/timeout/contract failures отримують стабільні fallback-коди.
