# Rubric

Кожен критерій має стан `good`, `issue`, `blocker` або `n/a`. Автоматичний сумарний бал заборонений.

- реальна користувацька цінність;
- гранулярність і composability;
- дублювання;
- назва та description;
- точність natural-language tool selection;
- строгість input/output schemas;
- structured content та actionable errors;
- read-only, additive, destructive й external-I/O semantics;
- Undo, dry-run, idempotency і retry;
- Revit API context і transactions;
- version, locale та worksharing compatibility;
- performance і context cost;
- доцільність у default або specialist toolset.

MCP annotations є hints для клієнта, а не safety enforcement. Для Revit mutation обов'язково перевіряй фактичний transaction/Undo контракт.

