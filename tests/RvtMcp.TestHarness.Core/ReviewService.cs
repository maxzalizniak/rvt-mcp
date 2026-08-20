using System.Text;
using Newtonsoft.Json;

namespace RvtMcp.TestHarness.Core;

public sealed class ReviewService
{
    private readonly HarnessPaths _paths;
    private readonly CatalogService _catalogService;

    public ReviewService(HarnessPaths paths, CatalogService catalogService)
    {
        _paths = paths;
        _catalogService = catalogService;
    }

    public ReviewPreparation Prepare(string toolName, int? revitYear)
    {
        var catalog = _catalogService.Load(_paths.CatalogPath);
        var tool = catalog.Tools.SingleOrDefault(item => item.Tool == toolName)
                   ?? throw new InvalidOperationException($"TOOL_NOT_IN_CATALOG:{toolName}");
        var directory = Path.Combine(_paths.ReviewRoot, Sanitize(tool.Toolset));
        Directory.CreateDirectory(directory);
        var dossierPath = Path.Combine(directory, toolName + ".md");
        if (!File.Exists(dossierPath))
        {
            File.WriteAllText(dossierPath, RenderDossier(tool, revitYear), new UTF8Encoding(false));
        }

        tool.Dossier = Path.GetRelativePath(_paths.RepositoryRoot, dossierPath).Replace('\\', '/');
        if (tool.ReviewStatus == "pending") tool.ReviewStatus = "prepared";
        _catalogService.Save(_paths.CatalogPath, catalog);
        WriteIndex(catalog);
        return new ReviewPreparation { Tool = tool, DossierPath = dossierPath };
    }

    public string Show(string toolName)
    {
        var catalog = _catalogService.Load(_paths.CatalogPath);
        var tool = catalog.Tools.SingleOrDefault(item => item.Tool == toolName)
                   ?? throw new InvalidOperationException($"TOOL_NOT_IN_CATALOG:{toolName}");
        if (string.IsNullOrWhiteSpace(tool.Dossier)) throw new InvalidOperationException($"DOSSIER_NOT_PREPARED:{toolName}");
        var path = Path.GetFullPath(Path.Combine(_paths.RepositoryRoot, tool.Dossier));
        return File.ReadAllText(path);
    }

    public ToolCatalogEntry RecordDecision(string toolName, string decision, string approvedBy, string note)
    {
        if (!HarnessValues.Decisions.Contains(decision)) throw new InvalidOperationException($"DECISION_INVALID:{decision}");
        if (!string.Equals(approvedBy, "user", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("USER_APPROVAL_REQUIRED");
        }

        var catalog = _catalogService.Load(_paths.CatalogPath);
        var tool = catalog.Tools.SingleOrDefault(item => item.Tool == toolName)
                   ?? throw new InvalidOperationException($"TOOL_NOT_IN_CATALOG:{toolName}");
        if (tool.ReviewStatus is not ("demonstrated" or "decided" or "verified"))
        {
            throw new InvalidOperationException("TOOL_MUST_BE_DEMONSTRATED_BEFORE_DECISION");
        }
        tool.Decision = decision;
        tool.DecisionNote = note;
        tool.DecisionRecordedUtc = DateTimeOffset.UtcNow;
        tool.ReviewStatus = "decided";
        _catalogService.Save(_paths.CatalogPath, catalog);
        WriteIndex(catalog);
        return tool;
    }

    public ToolCatalogEntry RecordDemonstration(string toolName, string runId, string recommendation)
    {
        var catalog = _catalogService.Load(_paths.CatalogPath);
        var tool = catalog.Tools.SingleOrDefault(item => item.Tool == toolName)
                   ?? throw new InvalidOperationException($"TOOL_NOT_IN_CATALOG:{toolName}");
        if (string.IsNullOrWhiteSpace(tool.Dossier)) throw new InvalidOperationException($"DOSSIER_NOT_PREPARED:{toolName}");

        var runDirectory = SafeRunDirectory(runId);
        var resultPath = Path.Combine(runDirectory, "result.json");
        if (!File.Exists(resultPath)) throw new InvalidOperationException($"RUN_NOT_FOUND:{runId}");
        var result = JsonConvert.DeserializeObject<RunResult>(File.ReadAllText(resultPath))
                     ?? throw new InvalidOperationException($"RUN_RESULT_INVALID:{runId}");
        var scenarioPath = Path.Combine(_paths.ScenarioRoot, result.ScenarioId + ".json");
        var scenario = File.Exists(scenarioPath)
            ? JsonConvert.DeserializeObject<ScenarioDefinition>(File.ReadAllText(scenarioPath))
            : null;
        if (scenario == null || !string.Equals(scenario.Tool, toolName, StringComparison.Ordinal))
            throw new InvalidOperationException("RUN_TOOL_MISMATCH");
        if (!result.Success) throw new InvalidOperationException("DEMONSTRATION_RUN_MUST_PASS");

        var dossierPath = Path.GetFullPath(Path.Combine(_paths.RepositoryRoot, tool.Dossier));
        var dossierRoot = Path.GetFullPath(_paths.ReviewRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!dossierPath.StartsWith(dossierRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DOSSIER_PATH_INVALID");
        var dossier = File.ReadAllText(dossierPath);
        var evidenceBlock = RenderEvidenceBlock(result, runDirectory, recommendation);
        dossier = ReplaceMarkedBlock(dossier, "runtime-evidence", evidenceBlock);
        File.WriteAllText(dossierPath, dossier, new UTF8Encoding(false));

        tool.ReviewStatus = "demonstrated";
        tool.TestStatus = "passed";
        tool.Recommendation = recommendation;
        _catalogService.Save(_paths.CatalogPath, catalog);
        WriteIndex(catalog);
        return tool;
    }

    private void WriteIndex(ToolCatalogDocument catalog)
    {
        Directory.CreateDirectory(_paths.ReviewRoot);
        var builder = new StringBuilder("# Guided tool review index\n\n");
        builder.AppendLine($"Оновлено: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        builder.AppendLine();
        builder.AppendLine("| Toolset | Tool | Review | Decision | Test | Lifecycle | Provenance |");
        builder.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var tool in catalog.Tools)
        {
            var label = string.IsNullOrWhiteSpace(tool.Dossier)
                ? $"`{tool.Tool}`"
                : $"[{tool.Tool}]({Path.GetRelativePath(_paths.ReviewRoot, Path.Combine(_paths.RepositoryRoot, tool.Dossier)).Replace('\\', '/')})";
            builder.AppendLine($"| {tool.Toolset} | {label} | {tool.ReviewStatus} | {tool.Decision ?? "—"} | {tool.TestStatus} | {tool.Lifecycle} | {tool.Provenance} |");
        }
        File.WriteAllText(Path.Combine(_paths.ReviewRoot, "index.md"), builder.ToString(), new UTF8Encoding(false));
    }

    private static string RenderDossier(ToolCatalogEntry tool, int? revitYear)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# Рев'ю інструмента: `{tool.Tool}`");
        builder.AppendLine();
        builder.AppendLine("## Статус");
        builder.AppendLine();
        builder.AppendLine("| Поле | Значення |");
        builder.AppendLine("|---|---|");
        builder.AppendLine($"| Набір інструментів (`Toolset`) | {DisplayToolset(tool.Toolset)} |");
        builder.AppendLine($"| Походження (`Provenance`) | {DisplayProvenance(tool.Provenance)} |");
        builder.AppendLine($"| Життєвий цикл (`Lifecycle`) | {DisplayLifecycle(tool.Lifecycle)} |");
        builder.AppendLine($"| Статус рев'ю (`Review status`) | {DisplayReviewStatus("prepared")} |");
        builder.AppendLine($"| Статус тестування (`Test status`) | {DisplayTestStatus(tool.TestStatus)} |");
        if (revitYear.HasValue) builder.AppendLine($"| Цільові версії (`Target Revit`) | `{revitYear}` |");
        builder.AppendLine("| Рішення (`Decision`) | очікується (`pending`) |");
        builder.AppendLine();
        builder.AppendLine("## Що робить інструмент");
        builder.AppendLine();
        builder.AppendLine(tool.Description ?? "Потребує опису під час review.");
        builder.AppendLine();
        builder.AppendLine("## Вхідні та вихідні дані");
        builder.AppendLine();
        builder.AppendLine("- Вхідні параметри: потребують пояснення під час review.");
        builder.AppendLine("- Фактична відповідь: буде додана після runtime demonstration.");
        builder.AppendLine();
        builder.AppendLine("### Технічний MCP-контракт");
        builder.AppendLine();
        builder.AppendLine("```json");
        builder.AppendLine(JsonConvert.SerializeObject(new
        {
            tool = tool.Tool,
            input_schema = tool.InputSchema,
            output_schema = tool.OutputSchema,
            annotations = tool.Annotations
        }, Formatting.Indented));
        builder.AppendLine("```");
        builder.AppendLine();
        builder.AppendLine("## Коли агент має його вибирати");
        builder.AppendLine();
        builder.AppendLine("- TODO: додати реальні natural-language prompts.");
        builder.AppendLine();
        builder.AppendLine("### Коли агент не має його вибирати");
        builder.AppendLine();
        builder.AppendLine("- TODO: додати prompts і сусідні задачі, для яких потрібен інший tool.");
        builder.AppendLine();
        builder.AppendLine("## Демонстрація на тестовій моделі");
        builder.AppendLine();
        builder.AppendLine("- Fixture: TODO");
        builder.AppendLine("- Позитивний сценарій: TODO");
        builder.AppendLine("- Негативний сценарій: TODO");
        builder.AppendLine("- Артефакти: TODO");
        builder.AppendLine();
        builder.AppendLine("## Перевірена поведінка");
        builder.AppendLine();
        builder.AppendLine("- Стан до/після: TODO");
        builder.AppendLine("- Undo, repeat-run, dry-run, save/reopen, idempotency і retry: TODO");
        builder.AppendLine();
        builder.AppendLine("## Як це реалізовано в Revit");
        builder.AppendLine();
        builder.AppendLine("TODO");
        builder.AppendLine();
        builder.AppendLine("### Обмеження Revit API та сумісності");
        builder.AppendLine();
        builder.AppendLine("TODO");
        builder.AppendLine();
        builder.AppendLine("## Дублікати та альтернативи");
        builder.AppendLine();
        builder.AppendLine("TODO");
        builder.AppendLine();
        builder.AppendLine("## Що добре");
        builder.AppendLine();
        builder.AppendLine("- TODO");
        builder.AppendLine();
        builder.AppendLine("## Що варто покращити");
        builder.AppendLine();
        builder.AppendLine("- TODO");
        builder.AppendLine();
        builder.AppendLine("## Оцінка за критеріями рев'ю");
        builder.AppendLine();
        builder.AppendLine("| Критерій | Стан | Підтвердження |");
        builder.AppendLine("|---|---|---|");
        foreach (var key in HarnessValues.RubricKeys) builder.AppendLine($"| {RubricLabel(key)} (`{key}`) | n/a | TODO |");
        builder.AppendLine();
        builder.AppendLine("## Рекомендація");
        builder.AppendLine();
        builder.AppendLine("Не сформована до runtime demonstration.");
        builder.AppendLine();
        builder.AppendLine("## Рішення користувача");
        builder.AppendLine();
        builder.AppendLine("Очікує демонстрації.");
        builder.AppendLine();
        builder.AppendLine("## Технічні докази запуску");
        builder.AppendLine();
        builder.AppendLine("<!-- runtime-evidence:start -->");
        builder.AppendLine("Runtime evidence ще не записано.");
        builder.AppendLine("<!-- runtime-evidence:end -->");
        return builder.ToString();
    }

    private static string RubricLabel(string key) => key switch
    {
        "user_value" => "Користувацька цінність",
        "granularity" => "Гранулярність і композиція",
        "duplication" => "Дублювання",
        "naming_description" => "Назва й опис",
        "tool_selection" => "Точність вибору агентом",
        "schemas" => "Схеми вхідних і вихідних даних",
        "structured_errors" => "Структуровані відповіді та помилки",
        "risk_semantics" => "Ризики й побічні ефекти",
        "undo_retry" => "Undo, dry-run і повторний запуск",
        "revit_transactions" => "Revit API та транзакції",
        "compatibility" => "Версії, локаль і worksharing",
        "performance_context" => "Швидкодія й context cost",
        "default_surface" => "Доцільність у default toolset",
        _ => key
    };

    private static string DisplayToolset(string value) => value switch
    {
        "meta" => Display("Системні можливості", value),
        "documents" => Display("Документи", value),
        "query" => Display("Запити", value),
        "geometry" => Display("Геометрія", value),
        "lint" => Display("Перевірка моделі", value),
        "create" => Display("Створення", value),
        "modify" => Display("Зміна", value),
        "delete" => Display("Видалення", value),
        "view" => Display("Види", value),
        "graphics" => Display("Графіка", value),
        "annotation" => Display("Анотації", value),
        "sheets" => Display("Аркуші", value),
        "schedule" => Display("Специфікації", value),
        "families" => Display("Сімейства", value),
        "materials" => Display("Матеріали", value),
        "parameters" => Display("Параметри", value),
        "organization" => Display("Організація проєкту", value),
        "rooms" => Display("Приміщення", value),
        "structural" => Display("Конструкції", value),
        "mep" => Display("Інженерні системи", value),
        "links" => Display("Зв'язки", value),
        "export" => Display("Експорт", value),
        "workflows" => Display("Робочі процеси", value),
        "toolbaker" => Display("ToolBaker", value),
        "kei" => Display("KEI", value),
        _ => $"`{value}`"
    };

    private static string DisplayProvenance(string value) => value switch
    {
        "upstream" => Display("оригінальний проєкт", value),
        "fork" => Display("форк", value),
        "modified_in_fork" => Display("змінено у форку", value),
        _ => $"`{value}`"
    };

    private static string DisplayLifecycle(string value) => value switch
    {
        "legacy_unreviewed" => Display("ще не переглянутий", value),
        "experimental" => Display("експериментальний", value),
        "stable" => Display("стабільний", value),
        "deprecated" => Display("застарілий", value),
        _ => $"`{value}`"
    };

    private static string DisplayReviewStatus(string value) => value switch
    {
        "pending" => Display("очікується", value),
        "prepared" => Display("підготовлено", value),
        "demonstrated" => Display("продемонстровано", value),
        "decided" => Display("рішення прийнято", value),
        "verified" => Display("перевірено після змін", value),
        _ => $"`{value}`"
    };

    private static string DisplayTestStatus(string value) => value switch
    {
        "missing" => Display("відсутній", value),
        "ready" => Display("готовий", value),
        "passed" => Display("пройдено", value),
        "failed" => Display("не пройдено", value),
        "exempt" => Display("виняток", value),
        _ => $"`{value}`"
    };

    private static string Display(string label, string rawValue) => $"{label} (`{rawValue}`)";

    private string SafeRunDirectory(string runId)
    {
        var root = Path.GetFullPath(_paths.RunRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var directory = Path.GetFullPath(Path.Combine(_paths.RunRoot, runId));
        if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("RUN_ID_INVALID");
        return directory;
    }

    private static string RenderEvidenceBlock(RunResult result, string runDirectory, string recommendation)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"- Run: `{result.RunId}`");
        builder.AppendLine($"- Result: `{(result.Success ? "passed" : "failed")}`");
        builder.AppendLine($"- Revit: `{result.RevitYear}`; fixture build: `{result.FixtureRevitBuild}`");
        builder.AppendLine($"- Fixture SHA-256: `{result.FixtureHash}`");
        builder.AppendLine($"- Report: `{Path.Combine(runDirectory, "index.html")}`");
        foreach (var evidence in result.Evidence) builder.AppendLine($"- Evidence: `{evidence}`");
        builder.AppendLine($"- Рекомендація агента: {recommendation}");
        builder.AppendLine("- Рішення користувача: очікується.");
        return builder.ToString().TrimEnd();
    }

    private static string ReplaceMarkedBlock(string source, string marker, string content)
    {
        var start = $"<!-- {marker}:start -->";
        var end = $"<!-- {marker}:end -->";
        var startIndex = source.IndexOf(start, StringComparison.Ordinal);
        var endIndex = source.IndexOf(end, StringComparison.Ordinal);
        var block = start + Environment.NewLine + content + Environment.NewLine + end;
        if (startIndex < 0 || endIndex < startIndex) return source.TrimEnd() + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
        return source[..startIndex] + block + source[(endIndex + end.Length)..];
    }

    private static string Sanitize(string value) =>
        string.Concat(value.Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));
}

public sealed class ReviewPreparation
{
    public ToolCatalogEntry Tool { get; init; } = new();
    public string DossierPath { get; init; } = string.Empty;
}
