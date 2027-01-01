import { Box, Chip, CircularProgress, Paper, Stack, TextField, ToggleButton, ToggleButtonGroup, Typography, useTheme } from "@mui/material";
import { useDrawingArea, useXScale } from "@mui/x-charts/hooks";
import { LineChart } from "@mui/x-charts/LineChart";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { getHistoryOptions } from "@/core/apis/generated/@tanstack/react-query.gen";
import type { TriggerRun, UsageHistory } from "@/core/apis/generated/types.gen";
import { providerColor, providerLabel, timeAxisHeight, windowColor, windowLabel } from "@/core/dashboard";
import { fmtDate, fmtDayLabel, fmtHour, fmtPercent } from "@/core/format";
import { QueryError } from "@components/QueryError";
import { useNow } from "@hooks/useNow";
import { visuallyHidden } from "@/view/theme";

type Range = "24h" | "7d" | "30d" | "90d" | "1y";
type Period = Range | "custom";

const periodLabel: Record<Period, string> = { "24h": "24 h", "7d": "7 d", "30d": "30 d", "90d": "90 d", "1y": "1 y", custom: "Custom" };
const dayMs = 86_400_000;

/** The value of a date field, in the time zone of the browser. */
const toDateInput = (time: number) => {
	const date = new Date(time);
	return new Date(time - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
};

/** The period between two date fields, both days included; null when a date is missing or the dates are reversed. */
export function customPeriod(from: string, to: string): { from: string; to: string } | null {
	const start = new Date(`${from}T00:00`);
	const end = new Date(`${to}T00:00`);
	if (Number.isNaN(start.getTime()) || Number.isNaN(end.getTime()) || start > end) return null;
	end.setDate(end.getDate() + 1);
	return { from: start.toISOString(), to: end.toISOString() };
}

const yAxis = [{ min: 0, max: 100, valueFormatter: (value: number) => `${value}%` }];

type Series = { key: string; label: string; color: string; data: (number | null)[] };

/** Series share a merged time axis and keep their last valid value until the next reading. */
export function toChart(history: UsageHistory, durations: Record<string, number | null>): { times: Date[]; series: Series[] } {
	const rangeEnd = Date.parse(history.to);
	const times = [
		...new Set([...history.series.flatMap((series) => series.points.map((point) => Date.parse(point.fetchedAt))), ...(Number.isFinite(rangeEnd) ? [rangeEnd] : [])]),
	].sort((a, b) => a - b);
	const series = history.series.map((item) => {
		const values = new Map(item.points.map((point) => [Date.parse(point.fetchedAt), Math.max(0, 100 - point.usedPercent)]));
		let lastValue: number | null = null;
		const data = times.map((time) => {
			lastValue = values.get(time) ?? lastValue;
			return lastValue;
		});
		const key = `${item.provider}:${item.windowId}`;
		return {
			key,
			label: `${providerLabel[item.provider]} · ${windowLabel({ id: item.windowId, windowDurationMinutes: durations[key] ?? null })}`,
			color: windowColor(item.provider, item.windowId),
			data,
		};
	});
	return { times: times.map((time) => new Date(time)), series };
}

/** Text alternative of the chart: per series, its lowest point and, unless the points are peaks, the remaining share at the end of the period. */
export function describeChart(series: Series[], peaks = false): string[] {
	return series.map((item) => {
		const values = item.data.filter((value): value is number => value !== null);
		if (values.length === 0) return `${item.label}: no reading over the period.`;
		if (peaks) return `${item.label}: lowest ${fmtPercent(Math.min(...values))} remaining over the period.`;
		return `${item.label}: ${fmtPercent(values.at(-1)!)} remaining at the end of the period, lowest ${fmtPercent(Math.min(...values))}.`;
	});
}

/** Short marks standing on the time axis: a line across the chart, in the colour of a series, reads as a drop of that series to 0%. */
const TriggerMarks = ({ runs }: { runs: TriggerRun[] }) => {
	const theme = useTheme();
	const { left, top, width, height } = useDrawingArea();
	const xScale = useXScale<"time">();
	const bottom = top + height;
	return runs.map((run) => {
		const x = xScale(new Date(run.startedAt));
		if (x === undefined || x < left || x > left + width) return null;
		return (
			<line
				key={run.id}
				className="trigger-mark"
				x1={x}
				x2={x}
				y1={bottom - 10}
				y2={bottom}
				stroke={run.status === "failed" ? theme.palette.error.main : providerColor[run.provider]}
				strokeWidth={2}
				strokeDasharray={run.manual ? "4 2" : undefined}
			/>
		);
	});
};

/** Usage history over a chosen period. Its own clock ticks every minute: the chart is never redrawn for a countdown. */
export const HistoryCard = ({ durations }: { durations: Record<string, number | null> }) => {
	const now = useNow(60_000);
	const [period, setPeriod] = useState<Period>("24h");
	const [customDates, setCustomDates] = useState(() => ({ from: toDateInput(Date.now() - 30 * dayMs), to: toDateInput(Date.now()) }));
	const custom = period === "custom" ? customPeriod(customDates.from, customDates.to) : null;
	const invalidDates = period === "custom" && !custom;
	const [hidden, setHidden] = useState<string[]>([]);
	// The previous period stays shown, dimmed, while the new one loads. A long one barely moves and reads many rows.
	const history = useQuery({
		...getHistoryOptions({ query: period === "custom" ? (custom ?? {}) : { range: period } }),
		enabled: !invalidDates,
		refetchInterval: period === "24h" || period === "7d" ? 60_000 : 300_000,
		placeholderData: keepPreviousData,
	});
	const { data, isPending } = history;
	const chart = useMemo(() => (data ? toChart(data, durations) : null), [data, durations]);
	const shown = useMemo(() => (chart?.series ?? []).filter((item) => !hidden.includes(item.key)), [chart, hidden]);
	// A reading holds until the next one: a slope would show values never read, for hours when the server was off.
	const curve = data?.peaks ? ("monotoneX" as const) : ("stepAfter" as const);
	const series = useMemo(
		() => shown.map((item) => ({ id: item.key, label: item.label, data: item.data, color: item.color, curve, showMark: false, connectNulls: false })),
		[shown, curve]
	);
	const span = data ? Date.parse(data.to) - Date.parse(data.from) : 0;
	const firstReading = chart?.times[0]?.getTime();
	const startsLate = data !== undefined && firstReading !== undefined && firstReading - Date.parse(data.from) > dayMs;
	const xAxis = useMemo(
		() => [
			{
				scaleType: "time" as const,
				height: timeAxisHeight,
				data: chart?.times ?? [],
				valueFormatter: (date: Date) => (span <= dayMs ? fmtHour(date) : span <= 7 * dayMs ? `${fmtDayLabel(date, now)} ${fmtHour(date)}` : fmtDate(date)),
			},
		],
		[chart, span, now]
	);
	const toggle = (key: string) => setHidden((current) => (current.includes(key) ? current.filter((item) => item !== key) : [...current, key]));

	return (
		<Paper component="section" aria-label="History" variant="outlined" sx={{ p: 2, height: "100%", opacity: history.isPlaceholderData ? 0.7 : 1 }}>
			<Stack direction="row" useFlexGap spacing={1} sx={{ flexWrap: "wrap", justifyContent: "space-between", alignItems: "center", mb: 1 }}>
				<Typography variant="h6" component="h2" sx={{ fontWeight: 700 }}>
					History · % remaining
				</Typography>
				<ToggleButtonGroup
					size="small"
					exclusive
					value={period}
					onChange={(_, value: Period | null) => value && setPeriod(value)}
					aria-label="History period"
					// On a phone, tighter buttons keep each label on one line.
					sx={{ "& .MuiToggleButton-root": { whiteSpace: "nowrap", px: { xs: 0.75, sm: 1.75 } } }}
				>
					{(Object.keys(periodLabel) as Period[]).map((key) => (
						<ToggleButton key={key} value={key}>
							{periodLabel[key]}
						</ToggleButton>
					))}
				</ToggleButtonGroup>
			</Stack>
			{period === "custom" && (
				<Stack direction="row" useFlexGap spacing={1.5} sx={{ flexWrap: "wrap", my: 1.5 }}>
					{(["from", "to"] as const).map((bound) => (
						<TextField
							key={bound}
							type="date"
							size="small"
							label={bound === "from" ? "From" : "To"}
							value={customDates[bound]}
							onChange={(event) => setCustomDates({ ...customDates, [bound]: event.target.value })}
							error={invalidDates}
							helperText={invalidDates && bound === "from" ? "Pick two dates, the first one before the second." : undefined}
							slotProps={{ inputLabel: { shrink: true } }}
						/>
					))}
				</Stack>
			)}
			{data !== undefined && (
				<Stack sx={{ mb: 1 }}>
					<QueryError query={history} subject="the history" />
				</Stack>
			)}
			{isPending ? (
				<CircularProgress />
			) : !data || !chart ? (
				<QueryError query={history} subject="the history" />
			) : chart.series.length === 0 ? (
				<Typography sx={{ color: "text.secondary", py: 4, textAlign: "center" }}>No reading over the period.</Typography>
			) : (
				<>
					<Stack component="fieldset" direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: "wrap", border: 0, p: 0, mx: 0, mt: 0, mb: 1, minWidth: 0 }}>
						<Box component="legend" sx={visuallyHidden}>
							Series shown on the chart
						</Box>
						{chart.series.map((series) => (
							<Chip
								key={series.key}
								size="small"
								label={series.label}
								variant={hidden.includes(series.key) ? "outlined" : "filled"}
								onClick={() => toggle(series.key)}
								aria-pressed={!hidden.includes(series.key)}
								sx={{ borderColor: series.color }}
							/>
						))}
					</Stack>
					<Box component="ul" aria-label="Chart summary" sx={visuallyHidden}>
						{describeChart(shown, data.peaks).map((line) => (
							<li key={line}>{line}</li>
						))}
					</Box>
					<LineChart height={280} skipAnimation hideLegend grid={{ horizontal: true }} xAxis={xAxis} yAxis={yAxis} series={series}>
						{/* Four triggers a day would cover a long period. */}
						<TriggerMarks runs={data.peaks ? [] : data.triggerRuns} />
					</LineChart>
					<Typography variant="caption" sx={{ color: "text.secondary" }}>
						{data.peaks
							? "Each point is the moment of highest use of its period (2 h to 1 day)."
							: "The last known value is carried over between readings. Marks at the bottom: triggers (dashed: manual, red: failed)."}
						{startsLate && ` First reading: ${fmtDate(firstReading)}.`}
					</Typography>
				</>
			)}
		</Paper>
	);
};
