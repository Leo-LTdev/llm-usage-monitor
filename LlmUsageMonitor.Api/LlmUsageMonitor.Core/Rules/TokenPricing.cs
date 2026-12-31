using System.Text.RegularExpressions;
using LlmUsageMonitor.Abstractions.Data;

namespace LlmUsageMonitor.Core.Rules;

/// <summary>
///     The cost of the tokens of a model: what the provider billed, or the API equivalent from the LiteLLM price table.
/// </summary>
public static partial class TokenPricing
{
	/// <summary>
	///     What a host charges for each local model, by its exact name in Ollama: running it is free, this price is fictional.
	///     The median of the hosts that sell the same model, one price per host, in the LiteLLM table and on OpenRouter (a
	///     reseller, not a host) on 2026-12-31. A single host sells Gemma 4 12B, above the price of the larger ones: it takes
	///     the price of Gemma 3 12B, half of it for the cache, as that host does.
	/// </summary>
	private static readonly Dictionary<string, ModelPrice> LocalPrices = new ModelPrice[]
	{
		new("gpt-oss:20b", 0.05e-6, 0.2e-6, 0.03e-6, null),
		new("gemma4:12b", 0.1e-6, 0.25e-6, 0.05e-6, null),
		new("qwen4:35b-a3b", 0.06e-6, 0.35e-6, 0.003e-6, null)
	}.ToDictionary(price => price.Model, StringComparer.Ordinal);

	/// <summary>
	///     The price table keys a model name may match, by order of preference: the exact name, then the name without its
	///     release date (<c>claude-haiku-4-5-20251001</c> → <c>claude-haiku-4-5</c>), then the Claude name with its version
	///     dots written as dashes, as GitHub Copilot names them (<c>claude-sonnet-4.5</c> → <c>claude-sonnet-4-5</c>).
	/// </summary>
	public static IReadOnlyList<string> Candidates(string model)
	{
		var undated = DateSuffix().Replace(model, "");
		var dashed = model.StartsWith("claude-", StringComparison.Ordinal) ? undated.Replace('.', '-') : undated;
		return new[] { model, undated, dashed }.Distinct(StringComparer.Ordinal).ToList();
	}

	/// <summary>
	///     Returns the price of the first candidate of <paramref name="model" /> found in <paramref name="prices" />, or the
	///     fictional one of a local model.
	/// </summary>
	public static ModelPrice? Resolve(Provider provider, string model, IReadOnlyDictionary<string, ModelPrice> prices)
	{
		if (provider == Provider.Local) return LocalPrices.GetValueOrDefault(model);
		return Candidates(model).Select(candidate => prices.GetValueOrDefault(candidate)).FirstOrDefault(price => price is { });
	}

	/// <summary>
	///     Cost at the flat per-token prices; the long context surcharges do not apply to hourly totals. The cache prices
	///     default to the input price when the table has none.
	/// </summary>
	public static TokenCost Cost(TokenCounts tokens, ModelPrice price)
	{
		var cacheRead = price.CacheReadPerToken ?? price.InputPerToken;
		var cacheWrite = price.CacheWritePerToken ?? price.InputPerToken;

		var usd = tokens.Input * price.InputPerToken
		          + tokens.CacheRead * cacheRead
		          + tokens.CacheWrite * cacheWrite
		          + tokens.Output * price.OutputPerToken;
		var savings = tokens.CacheRead * (price.InputPerToken - cacheRead);

		return new(usd, savings);
	}

	/// <summary>
	///     The cost billed by the provider, kept as is: no price table knows its discounts, nor its newest models.
	/// </summary>
	public static TokenCost Billed(BilledCost billed)
	{
		return new(
			billed.Input + billed.CacheRead + billed.CacheWrite + billed.Output,
			billed.CacheSavings,
			new(billed.Input, billed.CacheRead, billed.CacheWrite, billed.Output));
	}

	/// <summary>
	///     Splits the stored cost of <paramref name="tokens" /> by token type, in proportion to what each type costs at
	///     <paramref name="price" />, so the split always adds up to the stored cost even after a price change. Without a
	///     price (the model left the table), the split follows the token counts.
	/// </summary>
	public static TokenCostByType Split(TokenCounts tokens, double usd, ModelPrice? price)
	{
		var weights = price is { }
			? new TokenCostByType(
				tokens.Input * price.InputPerToken,
				tokens.CacheRead * (price.CacheReadPerToken ?? price.InputPerToken),
				tokens.CacheWrite * (price.CacheWritePerToken ?? price.InputPerToken),
				tokens.Output * price.OutputPerToken)
			: new TokenCostByType(tokens.Input, tokens.CacheRead, tokens.CacheWrite, tokens.Output);

		var total = weights.Input + weights.CacheRead + weights.CacheWrite + weights.Output;
		if (total <= 0) return TokenCostByType.Zero;

		var scale = usd / total;
		return new(weights.Input * scale, weights.CacheRead * scale, weights.CacheWrite * scale, weights.Output * scale);
	}

	[GeneratedRegex(@"-\d{8}$")]
	private static partial Regex DateSuffix();
}
