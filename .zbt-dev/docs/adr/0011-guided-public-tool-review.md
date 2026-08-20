# ADR 0011: Guided lifecycle review для public MCP tools

Date: 2026-08-19

Status: Accepted locally for implementation

## Контекст

Автоматична executable coverage не відповідає на питання, чи tool потрібний
користувачу, чи має правильну гранулярність, чи дублює інший contract і чи
має залишатися у default surface. Масове автоматичне перепроєктування понад
двохсот tools зробило б fork незрозумілим користувачу.

## Рішення

Розділити технічний test status, human review status, lifecycle, provenance і
product decision. Existing tools починають як `legacy_unreviewed`. Agent
готує dossier, fixture, positive/negative evidence, routing examples,
Revit/MCP rubric і рекомендацію для одного tool. Користувач окремо записує
рішення `keep|improve|merge|replace|hide_default|deprecate|remove|defer`.

Tools переглядаються за чинними Toolset blocks. Після індивідуальних рішень
формується block dependency/duplicate matrix; code changes починаються лише
після block-level confirmation. Змінений tool переходить у `verified` лише
після повторної демонстрації.

Новий unreviewed tool може бути лише `experimental` і не входить у default
surface. Автоматичний pass ніколи сам не переводить tool у `stable`.

## Альтернативи

- Автоматичний score/threshold відхилено: він підмінює product judgment.
- Реалізація змін одразу після кожного tool відхилена: пізніші tools у тому
  самому block можуть показати дублювання або кращу композицію.
- Один великий review document відхилено: окремі dossiers легше повторно
  відкривати, перевіряти й пов’язувати з evidence.

## Наслідки

- Catalog стає source of lifecycle governance поряд із golden drift check.
- Додаються project skills для harness execution і guided review.
- Review програма тривала й human-paced, але кожна зміна лишається зрозумілою.
- Upstream/fork provenance фіксує, де виникла проблема і чи є зміна свідомою
  divergence персонального fork.
