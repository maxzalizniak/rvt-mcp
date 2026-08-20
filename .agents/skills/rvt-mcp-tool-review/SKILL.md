---
name: rvt-mcp-tool-review
description: "Кероване human-in-the-loop рев'ю публічних rvt-mcp tools: dossier, демонстрація на fixture, natural-language routing, MCP schema, Revit API constraints, safety/Undo/idempotency, дублікати, rubric, рекомендація та запис рішення користувача. Використовувати для audit, design review, keep/improve/merge/replace/hide/deprecate/remove рішення щодо public tool. Не реалізовувати зміни до явного рішення користувача й block-level confirmation."
---

# rvt-mcp tool review

## Непорушні правила

1. Один tool демонструй і погоджуй окремо, навіть якщо fixtures і підготовка блока виконані пакетно.
2. Перед сесією прочитай [review-session.md](references/review-session.md) і [rubric.md](references/rubric.md).
3. Підготуй dossier командою `review prepare`; runtime evidence отримуй через `rvt-mcp-test-harness`. Dossier оформлюй human-first українською за структурою й правилами термінології з `review-session.md`, зберігаючи технічний MCP-контракт і повну rubric.
4. Test pass доводить технічну поведінку, але не цінність, правильну гранулярність або право бути у default toolset.
5. До рішення користувача дозволені аналіз, демонстрація й рекомендація. Не змінюй public tool.
6. `review record` виконуй лише після явного рішення користувача; `--approved-by user` не є заміною фактичній згоді.
7. `improve`, `merge`, `replace`, `hide_default`, `deprecate` і `remove` реалізуй лише після підтвердження всього change set для блока.
8. Upstream, fork і `modified_in_fork` розрізняй явно; divergence фіксуй як свідоме рішення.

## Результат сесії

- оновлений dossier з реальними evidence;
- статус `demonstrated`;
- рекомендація агента з trade-offs;
- окреме рішення користувача або `pending`;
- жодної неузгодженої production-зміни.

## Після рішення

Сформуй block-level change set, backward-compatibility plan і acceptance criteria. Реалізацію передай `develop-software-features` та `rvt-mcp-development`, потім повтори демонстрацію і лише після runtime acceptance встанови `verified`.
