import { describe, expect, it } from "vite-plus/test";
import { windowLabel } from "@/core/dashboard";
import type { UsageHistory } from "@/core/apis/generated/types.gen";
import { customPeriod, describeChart, toChart } from "@components/dashboard/HistoryCard";
import { describeUsageChart } from "@components/usage/UsageChart";

describe("history chart", () => {
	it("names the Gemini window without its duration, unknown to the history", () => {
		expect(windowLabel({ id: "gemini-weekly", windowDurationMinutes: null })).toBe("Weekly");
	});

	it("includes both days of a custom period and refuses missing or reversed dates", () => {
		expect(customPeriod("2026-03-01", "2026-03-02")).toEqual({ from: new Date(2026, 2, 1).toISOString(), to: new Date(2026, 2, 3).toISOString() });
		expect(customPeriod("2026-03-02", "2026-03-01")).toBeNull();
		expect(customPeriod("", "2026-03-01")).toBeNull();
	});

	it("carries the last known value through missing readings and to the range end", () => {
		const history: UsageHistory = {
			from: "2026-09-17T10:00:00Z",
			to: "2026-09-17T14:00:00Z",
			peaks: false,
			triggerRuns: [],
			series: [
				{
					provider: "claude",
					windowId: "five_hour",
					points: [
						{ fetchedAt: "2026-09-17T11:00:00Z", usedPercent: 10, resetsAt: null },
						{ fetchedAt: "2026-09-17T13:00:00Z", usedPercent: 20, resetsAt: null },
					],
				},
				{
					provider: "codex",
					windowId: "seven_day",
					points: [{ fetchedAt: "2026-09-17T12:00:00Z", usedPercent: 30, resetsAt: null }],
				},
			],
		};

		const chart = toChart(history, {});

		expect(chart.times.map((time) => time.toISOString())).toEqual([
			"2026-09-17T11:00:00.000Z",
			"2026-09-17T12:00:00.000Z",
			"2026-09-17T13:00:00.000Z",
			"2026-09-17T14:00:00.000Z",
		]);
		expect(chart.series[0].data).toEqual([90, 90, 80, 80]);
		expect(chart.series[0].color).toBe("#f4a261");
		expect(chart.series[1].data).toEqual([null, 70, 70, 70]);
	});

	it("describes each series in text for screen readers", () => {
		const series = [
			{ key: "claude:five_hour", label: "Claude · 5 h session", color: "", data: [90, 40, 80] },
			{ key: "codex:seven_day", label: "Codex · Weekly", color: "", data: [null, null] },
		];

		expect(describeChart(series)).toEqual(["Claude · 5 h session: 80% remaining at the end of the period, lowest 40%.", "Codex · Weekly: no reading over the period."]);
		// A peak is not the value at the end of the period.
		expect(describeChart(series, true)[0]).toBe("Claude · 5 h session: lowest 40% remaining over the period.");
	});

	it("describes the usage chart with the total and the busiest step of each provider", () => {
		const points = [
			{ start: new Date(2026, 8, 21).getTime(), claude: 10, codex: 0, copilot: 5, gemini: 0, local: 0 },
			{ start: new Date(2026, 8, 22).getTime(), claude: 30, codex: 0, copilot: 0, gemini: 0, local: 0 },
		];

		expect(describeUsageChart(points, "day", "cost")).toEqual([
			"Claude: $40.00 over the period, at most $30.00 (22 Sept).",
			"Codex: $0.00 over the period.",
			"Copilot: $5.00 over the period, at most $5.00 (21 Sept).",
			"Gemini: $0.00 over the period.",
			"Local: $0.00 over the period.",
		]);
	});
});
