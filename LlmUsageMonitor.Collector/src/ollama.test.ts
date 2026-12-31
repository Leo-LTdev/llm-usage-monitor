import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, describe, expect, it, vi } from "vite-plus/test";
import { findOllama, readJournal } from "./ollama";

/** A stand-in for journalctl, which writes its arguments then <lines>. */
const fakeJournalctl = (folder: string, script: string) =>
	fs.promises.writeFile(path.join(folder, "journalctl"), `#!/bin/sh\necho "$@" > "${folder}/arguments"\n${script}\n`, { mode: 0o755 });

const readAll = async (cursor?: string) => {
	const lines = [];
	for await (const line of readJournal(cursor)) lines.push(line);
	return lines;
};

describe.skipIf(process.platform !== "linux")("Ollama on Linux", () => {
	let folder: string;

	beforeEach(async () => {
		folder = await fs.promises.mkdtemp(path.join(os.tmpdir(), "llm-usage-ollama-"));
		vi.stubEnv("PATH", `${folder}${path.delimiter}${process.env.PATH}`);
		vi.stubEnv("XDG_CONFIG_HOME", folder);
	});

	afterEach(async () => {
		vi.unstubAllEnvs();
		await fs.promises.rm(folder, { recursive: true, force: true });
	});

	it("reads the lines of the journal after a position, those that are not text being empty", async () => {
		await fakeJournalctl(
			folder,
			`echo '{"__CURSOR":"s=1","__REALTIME_TIMESTAMP":"1798689600123456","MESSAGE":"loaded"}'\necho '{"__CURSOR":"s=2","__REALTIME_TIMESTAMP":"1798689600999999","MESSAGE":[27,91]}'`
		);

		expect(await readAll("s=0; rm -rf /")).toEqual([
			{ cursor: "s=1", time: 1798689600123, message: "loaded" },
			{ cursor: "s=2", time: 1798689600999, message: "" },
		]);
		expect(await fs.promises.readFile(path.join(folder, "arguments"), "utf-8")).toContain("--user-unit=ollama.service --unit=ollama.service");
		expect(await fs.promises.readFile(path.join(folder, "arguments"), "utf-8")).toContain("--after-cursor=s=0; rm -rf /\n");
	});

	it("fails when the journal cannot be read, or is cut", async () => {
		await fakeJournalctl(folder, "exit 1");
		await expect(readAll()).rejects.toThrow("journalctl failed (1)");

		await fakeJournalctl(folder, `echo '{"__CURSOR":'\nexec sleep 60`);
		await expect(readAll()).rejects.toThrow(SyntaxError);
	});

	it("is only followed where it runs as a service", async () => {
		if (!fs.existsSync("/etc/systemd/system/ollama.service")) expect(findOllama()).toBeUndefined();

		await fs.promises.mkdir(path.join(folder, "systemd", "user"), { recursive: true });
		await fs.promises.writeFile(path.join(folder, "systemd", "user", "ollama.service"), "");
		expect(findOllama()).toBeDefined();
	});
});
