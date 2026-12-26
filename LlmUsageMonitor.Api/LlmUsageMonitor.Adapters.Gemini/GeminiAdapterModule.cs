using LlmUsageMonitor.Abstractions.Injections;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmUsageMonitor.Adapters.Gemini;

/// <summary>
///     Gemini adapter: usage reader only, over the Antigravity CLI, which replaced the Gemini CLI for personal accounts. The
///     Free and AI Plus plans have a weekly limit and no 5-hour window to open, hence no prompt runner.
/// </summary>
public sealed class GeminiAdapterModule : IModule
{
	public void Load(IServiceCollection services, IConfiguration configuration)
	{
		services.Configure<GeminiOptions>(configuration.GetSection(GeminiOptions.Section));
		services.AddSingleton<IUsageReader, GeminiUsageReader>();
	}
}

public sealed class GeminiOptions
{
	public const string Section = "Gemini";

	/// <summary>The native executable of the Antigravity CLI, on the PATH by default.</summary>
	public string Executable { get; init; } = "agy";

	/// <summary>An empty directory used as working directory of the CLI; a temporary one by default.</summary>
	public string? WorkingDirectory { get; init; }

	public int ReadTimeoutSeconds { get; init; } = 30;

	internal string ResolveWorkingDirectory()
	{
		var directory = WorkingDirectory ?? Path.Combine(Path.GetTempPath(), "llm-usage-monitor", "gemini");
		Directory.CreateDirectory(directory);
		return directory;
	}
}
