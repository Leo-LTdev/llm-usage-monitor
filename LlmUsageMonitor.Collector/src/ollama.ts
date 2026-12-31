import { spawn } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { createInterface } from "node:readline";
import { env } from "./paths";
import { secureFetch } from "./secure-fetch";

const UNIT = "ollama.service";

export type JournalLine = { cursor: string; time: number; message: string };

/** The Ollama of the workstation. Neither its journal nor its API tells anything of a conversation. */
export type Ollama = {
	/** The lines of its journal after <cursor>, all of them without one. */
	readJournal(cursor?: string): AsyncIterable<JournalLine>;
	/** The models in memory; `undefined` when it does not answer, which never means that there is none. */
	listLoaded(): Promise<string[] | undefined>;
};

/** Ollama as a systemd service, of the user or of the machine. `undefined` elsewhere: only the journal dates its lines. */
export function findOllama(): Ollama | undefined {
	const folders = [path.join(env("XDG_CONFIG_HOME") ?? path.join(os.homedir(), ".config"), "systemd", "user"), "/etc/systemd/system"];
	const installed = process.platform === "linux" && folders.some((folder) => fs.existsSync(path.join(folder, UNIT)));
	return installed ? { readJournal, listLoaded } : undefined;
}

export async function* readJournal(cursor?: string): AsyncGenerator<JournalLine> {
	const position = cursor ? [`--after-cursor=${cursor}`] : [];
	const journal = spawn("journalctl", [`--user-unit=${UNIT}`, `--unit=${UNIT}`, "--output=json", "--output-fields=MESSAGE", "--no-pager", ...position], {
		stdio: ["ignore", "pipe", "ignore"],
	});
	const exit = new Promise<number | null>((resolve) => journal.on("error", () => resolve(-1)).on("close", resolve));
	try {
		for await (const line of createInterface({ input: journal.stdout })) {
			const entry = JSON.parse(line);
			// A message that is not text comes as a list of bytes.
			yield { cursor: entry.__CURSOR, time: Math.floor(Number(entry.__REALTIME_TIMESTAMP) / 1000), message: typeof entry.MESSAGE === "string" ? entry.MESSAGE : "" };
		}
		const code = await exit;
		if (code !== 0) throw new Error(`journalctl failed (${code})`);
	} finally {
		// Left halfway, it would wait for its reader and keep the run alive.
		journal.kill();
	}
}

async function listLoaded(): Promise<string[] | undefined> {
	try {
		const response = await secureFetch("http://127.0.0.1:11434/api/ps", { signal: AbortSignal.timeout(5_000) });
		return ((await response.json()) as { models: { model: string }[] }).models.map(({ model }) => model);
	} catch (error) {
		// Ollama is stopped.
		return (error as { cause?: { code?: string } }).cause?.code === "ECONNREFUSED" ? [] : undefined;
	}
}
