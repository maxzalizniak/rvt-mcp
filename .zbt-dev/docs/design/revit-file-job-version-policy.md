# Design: file-job version policy

Статус: Gate 2 погоджено, реалізується

Дата: 2026-08-18

База: `batch/workshared-central-replace` (`6db4e4c`).

## Проблема

`target_version` одночасно вибирав Revit runtime і неявно фільтрував вхідні
файли. Non-workshared RVT, який уже мав цільову версію, отримував
`TARGET_VERSION` до виконання `steps`. Через це загальний batch runtime
поводився як upgrade-only pipeline.

## Рішення

`target_version` визначає версію Revit і верхню межу сумісності. Новий
`version_policy` окремо визначає selection:

- `same_or_older` — default, виконувати steps для same та older;
- `upgrade_only` — виконувати лише для older;
- `same_version_only` — виконувати лише для same.

Newer source завжди завершується `SOURCE_VERSION_NEWER_THAN_TARGET` до open.
Explicit policy exclusion повертає `VERSION_POLICY_EXCLUDED`. У result
записуються effective `version_policy` та `upgrade_required`.

## Compatibility

Нові jobs записуються як schema v3 з явним policy. Відсутній policy у durable
schema v1/v2 не змінює поведінку незавершеної черги: non-workshared зберігає
legacy upgrade-only skip, а schema-v2 workshared зберігає вже реалізовану
same-or-older поведінку. Workshared upgrade як і раніше потребує
`allow_version_upgrade=true`.

## Acceptance

1. Same-version non-workshared RVT з default policy доходить до `steps`.
2. Older RVT з default policy виконує steps і має `upgrade_required=true`.
3. Explicit filters дають контрольований skip, newer source — failure.
4. Workshared backup/detach/SaveAsCentral lifecycle не змінюється.
5. Unit, tool-schema golden і документаційні перевірки проходять.

## Runtime acceptance — 2026-08-18

Позитивний job `20260818-113227-b2eea2f6` виконав original two-step
`Navisworks` workflow над disposable копіями шести моделей, які попередній job
`20260818-110129-6b102f1a` пропустив як `TARGET_VERSION`:

- ОВ A1, A2, A3, AП;
- ВК A2, A3.

Результат: `completed=6`, `failed=0`, `skipped=0`, `recovery=0`; обидва workers
завершилися з exit code 0. Для кожного result зафіксовано
`SourceVersion=2025`, `ResultVersion=2025`, `UpgradeRequired=false`,
`VersionPolicy=same_or_older`. Обидва steps успішні; verification повернув
рівно один non-template 3D view `Navisworks` із `DetailLevel=Fine`.

Перед тестом усі копії були SHA-256 ідентичні original на `M:`. Після save
кожен result отримав інший hash, а створений `.0001.rvt` залишився ідентичним
baseline. Повторна SHA-256 перевірка підтвердила, що всі шість original на
`M:` не змінилися.

Негативний job `20260818-113716-7a988a8f` запустив ту саму Revit 2025 модель
з explicit `version_policy=upgrade_only`: `skipped=1`, reason
`VERSION_POLICY_EXCLUDED`, `Steps=[]`, worker exit code 0.

Debug `RvtMcp.Plugin.dll` було підписано `CN=RvtMcp Local Development`;
Revit journal підтвердив `AddInCodeSigningStatus: Signed`. Після тестів не
залишилося Revit або batch-supervisor процесів. Journal також містить наявне
попередження про reference version conflicts (`RevitAPI*` 25.1 проти 25.4 та
Roslyn 4.8 проти 4.11); воно не завадило plugin startup або runtime jobs, але
залишається окремим packaging/dependency ризиком.
