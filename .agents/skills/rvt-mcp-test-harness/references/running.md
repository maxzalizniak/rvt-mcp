# Запуск harness

## Стабільний entry point

```powershell
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 catalog validate
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 plan --scenario <id> --revit <year>
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 fixture ensure --fixture <id> --revit <year>
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 run --scenario <id> --revit <year> --server <path>
```

Усі команди повертають JSON. Ненульовий exit code означає usage, contract, fixture або runtime failure.

## Профілі

- `contract`: без Revit, лише schema й routing contract.
- `smoke`: мала native fixture.
- `review`: human-visible copy; після демонстрації лишити відкритою.
- `persistence`: save, close, reopen.
- `upgrade`: legacy seed в isolated worker.
- `certification`: важка модель, лише явно.

## Безпека стану

- Перед mutation звір шлях із `.zbt-dev/runs/<run-id>/work/`.
- Не починай інший mutable review, поки попередня review-copy відкрита.
- Для `review` запитай користувача, чи закрити зі discard, чи зберегти як evidence.
- Не лікуй failure повторним запуском у baseline.

