import { execFile } from "node:child_process";
import os from "node:os";
import path from "node:path";

/** A running Claude Code session. Its conversation is never read. */
export type OpenSession = {
	id: string;
	name?: string;
	status: "busy" | "waiting" | "idle";
	/** What a waiting session is blocked on, e.g. `permission prompt`. */
	waitingFor?: string;
	openedAt: string;
};

/**
 * The running sessions, from `claude agents --json`: the supported way to read them from outside Claude Code. `undefined`
 * when it cannot answer (no Claude Code, too old): that never means that every session is over.
 */
export async function listOpenClaudeSessions(): Promise<OpenSession[] | undefined> {
	// The schedule may not have the PATH of the shell: the second one is the folder of the native installer.
	for (const command of ["claude", path.join(os.homedir(), ".local", "bin", "claude")]) {
		const output = await new Promise<string | undefined>((resolve) =>
			execFile(command, ["agents", "--json"], { timeout: 10_000, windowsHide: true }, (error, stdout) => resolve(error ? undefined : stdout))
		);
		if (output !== undefined) return parseOpenSessions(output);
	}
	return undefined;
}

export function parseOpenSessions(output: string): OpenSession[] | undefined {
	let entries: any;
	try {
		entries = JSON.parse(output);
	} catch {
		return undefined;
	}
	if (!Array.isArray(entries)) return undefined;

	const sessions = new Map<string, OpenSession>();
	for (const entry of entries) {
		if (typeof entry?.sessionId !== "string" || !Number.isFinite(entry.startedAt)) continue;
		sessions.set(entry.sessionId, {
			id: entry.sessionId,
			name: typeof entry.name === "string" ? entry.name : undefined,
			status: readStatus(entry),
			waitingFor: typeof entry.waitingFor === "string" ? entry.waitingFor : undefined,
			openedAt: new Date(entry.startedAt).toISOString(),
		});
	}
	return [...sessions.values()];
}

/** A background session without a process only has a `state`. An unknown value counts as busy: it never announces a false end. */
function readStatus({ status, state }: { status?: unknown; state?: unknown }): OpenSession["status"] {
	if (status === "idle") return "idle";
	return status === "waiting" || (status === undefined && state === "blocked") ? "waiting" : "busy";
}
