using Kepler.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting.Configuration;

/// <summary>Connects <c>kepler.conf</c> files and Kepler settings to <c>Microsoft.Extensions.Configuration</c>.</summary>
public static partial class KeplerConfiguration
{
    /// <summary>Adds a file in the Java stack's format. Sources added later override it.</summary>
    public static IConfigurationBuilder AddKeplerConf(this IConfigurationBuilder builder, string path, bool optional = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(path);
        return builder.Add(new KeplerConfSource(path, optional));
    }

    /// <summary>Takes a snapshot, and logs the Kepler keys that have no effect.</summary>
    public static Settings ToKeplerSettings(this IConfiguration configuration, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var settings = new Settings(configuration.AsEnumerable()
            .Where(entry => entry.Value is not null)
            .Select(entry => KeyValuePair.Create(entry.Key, entry.Value!)));
        if (logger is not null)
        {
            foreach (var key in settings.UnusedKeplerKeys(KeplerKeys.All))
            {
                LogUnusedKey(logger, key);
            }
        }

        return settings;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting {Key} has no effect in the .NET stack")]
    private static partial void LogUnusedKey(ILogger logger, string key);

    private sealed class KeplerConfSource(string path, bool optional) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new KeplerConfProvider(path, optional);
    }

    private sealed class KeplerConfProvider(string path, bool optional) : ConfigurationProvider
    {
        public override void Load()
        {
            if (optional && !File.Exists(path))
            {
                return;
            }

            using var file = File.OpenRead(path);
            var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var (key, value) in JavaProperties.Read(file))
                {
                    data[key] = value;
                }
            }
            catch (FormatException malformed)
            {
                throw new FormatException($"{path}: {malformed.Message}", malformed);
            }

            Data = data;
        }
    }
}
