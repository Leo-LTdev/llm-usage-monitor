import { describe, expect, it } from "vite-plus/test";
import { parseOpenSessions } from "./sessions";

const startedAt = Date.parse("2026-12-27T10:00:00.000Z");
const entry = (fields: object) => ({ sessionId: "s1", pid: 1, cwd: "/home/me/project", kind: "interactive", startedAt, ...fields });
const parseOne = (fields: object) => parseOpenSessions(JSON.stringify([entry(fields)]))?.[0];

describe("open sessions of Claude Code", () => {
	it("keeps the state and the name, never the folder", () => {
		expect(parseOne({ name: "Home server", status: "waiting", waitingFor: "permission prompt" })).toEqual({
			id: "s1",
			name: "Home server",
			status: "waiting",
			waitingFor: "permission prompt",
			openedAt: "2026-12-27T10:00:00.000Z",
		});
	});

	it("reads the state of a background session without a process", () => {
		expect(parseOne({ kind: "background", state: "working" })?.status).toBe("busy");
		expect(parseOne({ kind: "background", state: "blocked" })?.status).toBe("waiting");
	});

	it("never announces the end of a session in an unknown state", () => {
		expect(parseOne({ status: "compacting" })?.status).toBe("busy");
		expect(parseOne({ status: "idle", state: "working" })?.status).toBe("idle");
	});

	it("tells an unusable answer from no session", () => {
		expect(parseOpenSessions("[]")).toEqual([]);
		expect(parseOpenSessions("error: unknown option '--json'")).toBeUndefined();
		expect(parseOpenSessions('{"error":"x"}')).toBeUndefined();
		expect(parseOpenSessions('[{"pid":1},null]')).toEqual([]);
	});
});
