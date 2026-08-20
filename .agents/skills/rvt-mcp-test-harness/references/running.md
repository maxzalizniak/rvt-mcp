# Запуск harness

## Стабільний entry point

```powershell
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 catalog validate
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 plan --scenario <id> --revit <year>
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 fixture ensure --fixture <id> --revit <year>
powershell -ExecutionPolicy Bypass -File .zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 run --scenario <id> --revit <year> --server <path>
```

Усі команди повертають JSON. Ненульовий exit code означає usage, contract, fixture або runtime failure.

## Task-owned test session

- Runtime-профіль автоматично отримує owner fingerprint із
  `RVT_MCP_SESSION_OWNER`, `CODEX_THREAD_ID` або `CODEX_SESSION_ID`.
- Перший run запускає `role=test` Revit потрібного року; наступні runs цієї
  самої задачі повторно використовують той самий `target_id` і PID.
- Test target іншої задачі має `ownership=other`: harness його не вибирає,
  навіть якщо збігається рік Revit.
- На час run harness тримає lease для `owner_id + Revit year`. Другий
  одночасний run завершується `TARGET_LEASE_HELD`; він не чекає й не запускає
  додатковий Revit.
- `contract` не запускає Revit і не бере lease.

## Профілі

- `contract`: без Revit, лише schema й routing contract.
- `smoke`: мала native fixture.
- `review`: human-visible copy; після демонстрації лишити відкритою.
- `persistence`: save, close, reopen.
- `upgrade`: legacy seed в isolated worker.
- `certification`: важка модель, лише явно.

## Безпека стану

- Перед mutation звір шлях із `.zbt-dev/runs/<run-id>/work/`.
- Перед runtime scenario harness виконує dirty-state preflight. Будь-який
  залишений відкритий документ дає `TEST_SESSION_DIRTY`; невідому модель не
  закривати автоматично.
- Cleanup активує й закриває з `discard_changes=true` лише точний `${work_file}`
  поточного run, повторно перевіряє список документів і залишає Revit process
  запущеним.
- Не починай інший mutable review, поки попередня review-copy відкрита.
- Для `review` запитай користувача, чи закрити зі discard, чи зберегти як evidence.
- Не лікуй failure повторним запуском у baseline.
