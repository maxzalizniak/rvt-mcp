# Windows environment для керованого запуску Revit

Оновлено: 2026-08-18

## Мета і межі

Визначити, як `rvt-mcp`, запущений MCP-host із урізаним environment, має
створювати Revit workers так, щоб Autodesk Licensing Agent отримував звичайне
користувацьке Windows-середовище. Не змінювати Autodesk licensing configuration
і не переносити секрети MCP-host до Revit.

## Критерії оцінювання

- незалежність від Codex, Claude або іншого MCP-host;
- стандартний machine/user environment поточного Windows-користувача;
- збереження точного PID і трьох `RVT_MCP_*` змінних;
- відсутність успадкування host-specific секретів;
- відсутність нової runtime dependency.

## Пошукове покриття

Перший прохід розглянув чотири класи рішень: env у MCP config, merge
machine/user registry values через .NET, Win32 `CreateEnvironmentBlock` і shell
launch. Перед другим проходом сформовано гіпотези, що config-only залежить від
host, registry merge пропускає динамічні змінні, `CreateEnvironmentBlock`
найточніше відтворює desktop launch, а shell launch ускладнює PID/env control.

## Порівняння рішень

| Рішення | Стан і актуальність | Ліцензія | Переваги | Обмеження | Відповідність |
|---|---|---|---|---|---|
| Env у MCP config | Підтримується host-ами по-різному | n/a | Простий workaround | Дублює Windows environment, host-specific, ризик секретів | Низька |
| `EnvironmentVariableTarget.User/Machine` | Чинний .NET API | MIT/.NET | Без P/Invoke | Це registry values, не повний process block | Середня |
| `CreateEnvironmentBlock` | Чинний Win32 API | Windows SDK | Повний environment для user token, без host env | Потрібен малий P/Invoke і коректне звільнення | Висока |
| `UseShellExecute=true` | Чинний .NET API | MIT/.NET | Shell формує звичайний launch | Не можна модифікувати `ProcessStartInfo.Environment`; слабший контроль | Низька |

## Корисні архітектурні підходи

Environment є частиною process-launch contract. Його треба нормалізувати на
межі server → Revit, а не вимагати однакової поведінки від кожного MCP-host.
Створений блок слід очистити від залежності від поточного процесу
(`bInherit=false`) і лише після цього додати явні `RVT_MCP_*` значення.

## Рекомендація

Додати server helper, який відкриває token поточного процесу, викликає
`CreateEnvironmentBlock`, копіює Unicode entries у `ProcessStartInfo.Environment`
і гарантовано викликає `DestroyEnvironmentBlock` та `CloseHandle`. За помилки
не запускати Revit із завідомо урізаним environment, а повернути launch failure.

## Вплив на прототип

Застосувати helper у `BatchSupervisor.StartRevitWorker` та
`SessionManager.EnsureSessionAsync`. Додати unit-тести стандартних Windows keys
і runtime smoke, де server навмисно стартує з мінімальним environment.

## Ризики й відкриті питання

- Runtime smoke має підтвердити, що Autodesk agent реєструється з відновленим
  environment у реальному Revit 2025.
- `CreateEnvironmentBlock` повертає значення поточного user profile; server не
  повинен накладати весь sanitized host environment поверх нього.
- Окремо потрібна fail-fast валідація batch steps, бо production job містив
  `Tool=null` і порожні params.

## Джерела

- Microsoft Learn, `CreateEnvironmentBlock function`, офіційна документація,
  перевірено 2026-08-18: https://learn.microsoft.com/en-us/windows/win32/api/userenv/nf-userenv-createenvironmentblock
- Microsoft Learn, `ProcessStartInfo.Environment`, офіційна документація,
  перевірено 2026-08-18: https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.environment
- Microsoft Learn, `Environment.GetEnvironmentVariable`, офіційна документація,
  перевірено 2026-08-18: https://learn.microsoft.com/en-us/dotnet/api/system.environment.getenvironmentvariable
- Autodesk Support, `ADLSDK_STATUS_AUTH_PENDING ... waiting for Agent to connect`,
  офіційна документація, перевірено 2026-08-18: https://www.autodesk.com/support/technical/article/caas/sfdcarticles/sfdcarticles/Licensing-error-ADLSDK-STATUS-AUTH-PENDING-1-timed-out-after-30-0-sec.html

## Історія змін

- 2026-08-18: первинне дослідження після порівняння successful smoke і
  production batch environments.
