# Feature record: rvt-mcp test harness

Оновлено: 2026-08-19

## Стан

Етап: pilot implementation complete; legacy upgrade і guided block review очікують окремого наступного циклу.

Гілка: `testing/test-harness` від `fork/main` (`100e333`).

## Goals

- малі відтворювані fixtures і content-addressed cache;
- public MCP scenarios з human і machine-readable evidence;
- ранній full preflight для дорогих file jobs;
- guided review і user decision для кожного exposed tool;
- multi-version generation і legacy upgrade seeds.

## Non-goals

- автоматичне продуктове схвалення tools;
- використання робочих моделей у default tests;
- cloud APS backend у першій версії;
- commit, push, PR або release без окремого дозволу.

## Acceptance criteria

1. Contracts і catalog проходять static validation.
2. Cached fixture reuse не запускає Revit і зберігає baseline hash.
3. Pilot tools створюють JSON/JUnit/HTML evidence у Revit 2025/2026. — виконано для native fixture scenarios.
4. Full preflight ловить invalid code/output до source open. — виконано runtime у Revit 2025.
5. Кожен public tool має незалежні review/test/lifecycle/provenance fields.
6. `stable` і product changes потребують записаного user decision.

## Артефакти

- Research: `../research/revit-test-harness.md`
- Design/test plan: `revit-test-harness.md`
- Architecture: `../adr/0010-revit-test-harness-and-fixture-cache.md`
- Tool lifecycle: `../adr/0011-guided-public-tool-review.md`
- Runtime evidence: `.zbt-dev/runs/<run-id>/`; ключові runs наведено нижче.

## Runtime evidence

- Revit 2025: `revit_create_level`, `revit_capture_view_image`, `revit_save_document` — passed.
- Revit 2026: ті самі mutation/visual/persistence scenarios — passed.
- `revit_get_current_view_info`: positive review і точний negative no-document contract — passed у 2025/2026; dossier має статус `demonstrated`, user decision відсутнє.
- Full file-job smoke: `20260819-122048497-revit-start-file-job-full-preflight-smoke` — compilation, I/O, SaveAs canary (7.373 s), open, save, close і reopen verification passed.
- Invalid code: `20260819-121510871-revit-start-file-job-preflight-invalid-code` — `DYNAMIC_CODE_COMPILATION_FAILED` до source open.
- Output collision: `20260819-121857825-revit-start-file-job-preflight-output-collision` — `OUTPUT_COLLIDES_WITH_INPUT` до canary/source open.
- Baseline integrity і cache reuse підтверджені; Revit 2025 crash через toast animation виправлено та persistence повторно пройдено.

## Рішення

- Custom hybrid harness поверх чинних MCP/session/file-job paths.
- Recipe-first local cache; binary legacy seeds у GitHub Release.
- Lazy fixture generation, не під час звичайного build.
- Один tool демонструється й вирішується окремо; implementation — після
  завершення логічного Toolset block.

## Відкриті зовнішні залежності

- Revit 2019–2021 seed generation виконується на іншій машині користувача.
- GitHub Release publish потребує окремого дозволу й відновлення `gh` auth.
- Upgrade 2019→2025 та 2025→2026 потребує імпорту legacy Revit 2019 seed; release manifest навмисно порожній до появи перевіреного asset.

## Наступна дія

Провести з користувачем human review першого dossier і почати блок `meta/documents/query`. Legacy upgrade запустити після імпорту перевіреного Revit 2019 seed; commit/push/release — лише після окремого дозволу.
