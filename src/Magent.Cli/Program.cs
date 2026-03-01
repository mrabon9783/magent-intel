using System.Text.Json;
using Magent.Cli;
using Magent.Core;
using Magent.Esi;
using Microsoft.Extensions.Logging;

var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole(options =>
{
    options.TimestampFormat = string.Empty;
}));
var logger = loggerFactory.CreateLogger("magent-intel");

var names = await ReadNamesAsync(args);
if (names.Count == 0)
{
    logger.LogInformation("Usage: magent-intel [name1 name2 ...] | magent-intel \"name1,name2\"");
    logger.LogInformation("       echo \"Name1\\nName2\" | magent-intel");
    return 0;
}

var config = LoadConfig(logger);
var esi = new EsiClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, loggerFactory.CreateLogger<EsiClient>());
var runner = new IntelRunner(logger, esi);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

return await runner.PasteAsync(config, names, cts.Token);

static IntelPasteConfig LoadConfig(ILogger logger)
{
    var path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".magent-intel", "config.json");

    if (!File.Exists(path))
    {
        return new IntelPasteConfig();
    }

    try
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<IntelPasteConfig>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
               ?? new IntelPasteConfig();
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Failed to load config from {Path}. Using defaults.", path);
        return new IntelPasteConfig();
    }
}

static async Task<IReadOnlyList<string>> ReadNamesAsync(string[] args)
{
    var cleaned = args.Where(x => !x.StartsWith("--", StringComparison.Ordinal)).ToList();
    if (cleaned.Count == 1 && cleaned[0].Contains(','))
    {
        return cleaned[0].Split(',').Select(x => x.Trim()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }

    if (cleaned.Count > 0)
    {
        return cleaned.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }

    if (!Console.IsInputRedirected)
    {
        return [];
    }

    var input = await Console.In.ReadToEndAsync();
    return input.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Trim())
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}
