import { describe, expect, it } from "vite-plus/test";
import { sessionPosition, toTimeline } from "@/core/timeline";
import { claude, fixtureNow } from "./fixtures";

describe("shared timeline", () => {
	it("preserves the duration ratio between a session and a week", () => {
		const now = fixtureNow;
		const chart = toTimeline([claude], now);
		const session = chart.rows.find((row) => row.window.id === "five_hour")!.timing!;
		const week = chart.rows.find((row) => row.window.id === "seven_day")!.timing!;
		const width = (range: typeof session) => chart.position(range.end) - chart.position(range.start);
		expect(width(week) / width(session)).toBeCloseTo(168 / 5);
		expect(chart.start).toBeLessThanOrEqual(week.start);
		expect(chart.end).toBeGreaterThan(week.end);
		expect(chart.position(now)).toBeGreaterThan(0);
		expect(chart.position(now)).toBeLessThan(100);
	});
	it("gives a session of a few hours the whole width, and leaves the longer windows on the shared axis", () => {
		const chart = toTimeline([claude], fixtureNow);
		const timing = (id: string) => chart.rows.find((row) => row.window.id === id)!.timing!;
		const { start, end } = timing("five_hour");
		const position = sessionPosition({ start, end })!;
		expect([start - 1, start, (start + end) / 2, end, end + 1].map(position)).toEqual([0, 0, 50, 100, 100]);
		expect(sessionPosition(timing("seven_day"))).toBeNull();
		expect(sessionPosition(null)).toBeNull();
		expect(sessionPosition({ start: Number.NaN, end })).toBeNull();
	});
	it("keeps an empty or undated timeline finite without inventing a window", () => {
		const now = fixtureNow;
		const empty = toTimeline([], now);
		expect(empty.rows).toEqual([]);
		expect(Number.isFinite(empty.position(now))).toBe(true);
		const chart = toTimeline(
			[{ ...claude, lastReading: { fetchedAt: new Date(now).toISOString(), windows: [{ id: "unknown", usedPercent: 0, resetsAt: null, windowDurationMinutes: null }] } }],
			now
		);
		expect(chart.rows[0].timing).toBeNull();
	});
	it("marks every Monday midnight of the range", () => {
		const chart = toTimeline([claude], fixtureNow);
		const expected: number[] = [];
		for (const day = new Date(chart.start); day.getTime() < chart.end; day.setDate(day.getDate() + 1)) {
			if (day.getDay() === 1) expected.push(day.getTime());
		}
		expect(expected.length).toBeGreaterThan(0);
		expect(chart.mondays).toEqual(expected);
		expect(toTimeline([], new Date(2026, 8, 22, 12).getTime()).mondays).toEqual([]);
		expect(toTimeline([], new Date(2026, 8, 21, 12).getTime()).mondays).toEqual([new Date(2026, 8, 21).getTime()]);
	});
	it("includes now after all windows have expired", () => {
		const now = fixtureNow + 30 * 86400000;
		const chart = toTimeline([claude], now);
		expect(chart.end).toBeGreaterThan(now);
		expect(chart.ticks.length).toBeLessThanOrEqual(10);
	});
});
