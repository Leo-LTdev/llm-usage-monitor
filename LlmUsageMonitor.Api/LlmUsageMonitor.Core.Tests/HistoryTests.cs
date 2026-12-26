using LlmUsageMonitor.Core.Services;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.Core.Tests;

public sealed class HistoryTests
{
	[Theory]
	[InlineData(1, 5, false)]
	[InlineData(7, 60, false)]
	[InlineData(30, 120, true)]
	[InlineData(90, 360, true)]
	[InlineData(365, 1440, true)]
	public async Task The_resolution_follows_the_range_and_a_long_one_reads_the_peaks(int days, int bucketMinutes, bool peaks)
	{
		var harness = new TestHarness();

		var history = await new HistoryService(harness.Snapshots, harness.Runs, harness.Time).Get(null, null, TimeSpan.FromDays(days), TestContext.Current.CancellationToken);

		harness.Snapshots.LastRead.ShouldBe((TimeSpan.FromMinutes(bucketMinutes), peaks));
		history.Peaks.ShouldBe(peaks);
		(history.From, history.To).ShouldBe((TestHarness.Start.AddDays(-days), TestHarness.Start));
	}

	[Fact]
	public async Task A_period_ending_later_is_cut_at_the_current_time()
	{
		var harness = new TestHarness();

		var history = await new HistoryService(harness.Snapshots, harness.Runs, harness.Time)
			.Get(null, null, TestHarness.Start.AddHours(-20), TestHarness.Start.AddDays(3), TestContext.Current.CancellationToken);

		(history.From, history.To).ShouldBe((TestHarness.Start.AddHours(-20), TestHarness.Start));
		harness.Snapshots.LastRead.ShouldBe((TimeSpan.FromMinutes(5), false));
	}
}
