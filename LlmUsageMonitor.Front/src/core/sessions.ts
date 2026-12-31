import type { AiSession } from "@/core/apis/generated/types.gen";
import { fmtSpan } from "@/core/format";

/** The workstations upload at least every minute: beyond, the state shown is the last one before it went to sleep or offline. */
const STALE_MS = 3 * 60_000;

/** What Claude Code waits for when a tool needs the approval of the user; the other waits are questions. */
const approvals = ["permission prompt", "sandbox request", "worker request"];

export type SessionState = { label: string; color: "default" | "success" | "warning"; detail: string };

/** What a session is doing, and for how long. */
export function sessionState(session: AiSession, now: number): SessionState {
	const span = fmtSpan(now - Date.parse(session.statusSince));
	if (session.status === "closed") return { label: "Closed", color: "default", detail: `${span} ago` };
	if (now - Date.parse(session.seenAt) > STALE_MS) return { label: "No news", color: "default", detail: `workstation silent for ${fmtSpan(now - Date.parse(session.seenAt))}` };
	if (session.status === "busy") return { label: "Working", color: "success", detail: `for ${span}` };
	if (session.status === "idle") return { label: "Idle", color: "default", detail: `for ${span}` };
	return { label: approvals.includes(session.waitingFor ?? "") ? "Needs your approval" : "Waiting for you", color: "warning", detail: `for ${span}` };
}
