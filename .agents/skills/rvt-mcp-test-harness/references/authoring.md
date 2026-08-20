# Авторинг scenario і fixture

## Scenario

Scenario зберігається у `tests/TestHarness/scenarios/` і відповідає `schemas/scenario.schema.json`.

- Один scenario має один primary `tool`.
- `observations_before` і `observations_after` містять лише необхідні вимірювання та lifecycle calls.
- Аргументи шляхів використовують variables `${work_file}`, `${run_dir}`, `${evidence_dir}`, `${temp_dir}`.
- Positive assertion перевіряє значущий результат, а не тільки відсутність exception.
- Додавай релевантний negative scenario для validation, safety або recovery.
- Performance budget має бути вимірюваним і не приховувати warm-up.

## Fixture

Recipe зберігається у `tests/TestHarness/fixtures/recipes/`.

- Recipe описує мінімальну модель, потрібну для поведінки, а не копію production-проєкту.
- Cache key охоплює canonical recipe, builder version, Revit year/build, locale й dependency hashes.
- Generated fixture створюється portable generator-ом.
- Seeded fixture перевіряється за release manifest та SHA-256.
- Для upgrade одна seed-модель на source version перевикористовується для кількох target versions.

