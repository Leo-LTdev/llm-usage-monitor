import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { readJson, writeAtomic } from "./files";
import { env } from "./paths";

/** `null`: the default of the assistant. */
export type AssistantSetup = { model: string | null; effort: string | null };

/** What the new AI sessions of the workstation start with; an assistant is `null` when it is not installed. */
export type SessionSetup = { guide: string } & Record<AssistantName, AssistantSetup | null>;

export const ASSISTANTS = ["claude", "codex", "copilot", "gemini"] as const;
export type AssistantName = (typeof ASSISTANTS)[number];

type Assistant = {
	/** Its settings folder: it exists once the assistant ran. */
	home: string;
	/** What it reads at the start of every session. */
	instructions: string;
	efforts: string[];
	read: () => Promise<AssistantSetup>;
	write: (setup: AssistantSetup) => Promise<void>;
};

type Json = Record<string, any>;

function assistants(): Record<AssistantName, Assistant> {
	const claude = env("CLAUDE_CONFIG_DIR") ?? path.join(os.homedir(), ".claude");
	const codex = env("CODEX_HOME") ?? path.join(os.homedir(), ".codex");
	const copilot = env("COPILOT_HOME") ?? path.join(os.homedir(), ".copilot");
	const gemini = path.join(os.homedir(), ".gemini");
	const claudeSettings = path.join(claude, "settings.json");
	const codexConfig = path.join(codex, "config.toml");
	const copilotSettings = path.join(copilot, "settings.json");
	const geminiSettings = path.join(gemini, "antigravity-cli", "settings.json");
	return {
		claude: {
			home: claude,
			instructions: path.join(claude, "CLAUDE.md"),
			efforts: ["low", "medium", "high", "xhigh"],
			read: async () => {
				const { model, modelSettings } = await readSettings(claudeSettings);
				return { model: text(model), effort: text(modelSettings?.[model]?.effortLevel) };
			},
			write: ({ model, effort }) =>
				editSettings(claudeSettings, (settings) => {
					set(settings, "model", model);
					if (!model || (!effort && !settings.modelSettings?.[model])) return;
					settings.modelSettings ??= {};
					settings.modelSettings[model] ??= {};
					set(settings.modelSettings[model], "effortLevel", effort);
				}),
		},
		codex: {
			home: codex,
			instructions: path.join(codex, "AGENTS.md"),
			efforts: ["low", "medium", "high", "xhigh", "max", "ultra"],
			read: async () => {
				const { head } = splitToml(await readText(codexConfig));
				return { model: readTomlKey(head, "model"), effort: readTomlKey(head, "model_reasoning_effort") };
			},
			write: async ({ model, effort }) => {
				const { head, tables } = splitToml(await readText(codexConfig));
				await replaceText(codexConfig, writeTomlKey(writeTomlKey(head, "model_reasoning_effort", effort), "model", model) + tables);
			},
		},
		copilot: {
			home: copilot,
			instructions: path.join(copilot, "copilot-instructions.md"),
			efforts: ["none", "low", "medium", "high", "xhigh", "max"],
			read: async () => {
				const { model, effortLevel } = await readSettings(copilotSettings);
				return { model: text(model), effort: text(effortLevel) };
			},
			write: ({ model, effort }) =>
				editSettings(copilotSettings, (settings) => {
					set(settings, "model", model);
					set(settings, "effortLevel", effort);
				}),
		},
		gemini: {
			home: gemini,
			instructions: path.join(gemini, "GEMINI.md"),
			// The Antigravity CLI has no such setting: the effort is part of the name of the model.
			efforts: [],
			read: async () => ({ model: text((await readSettings(geminiSettings)).model), effort: null }),
			write: ({ model }) => editSettings(geminiSettings, (settings) => set(settings, "model", model)),
		},
	};
}

/** The guide lives next to the `CLAUDE.md` that imports it; the other assistants read it through a link. */
export const guideFile = (): string => path.join(assistants().claude.home, "guide.md");

export async function readSetup(): Promise<SessionSetup> {
	const all = assistants();
	const guide = (await readText(guideFile())).trimEnd();
	const entries = await Promise.all(
		ASSISTANTS.map(async (name) => {
			if (!fs.existsSync(all[name].home)) return [name, null];
			const { model, effort } = await all[name].read();
			// A level the monitor does not know (`minimal`) is shown as the default, and stays as long as nobody changes it.
			return [name, { model, effort: effort && all[name].efforts.includes(effort) ? effort : null }];
		})
	);
	return { guide, ...(Object.fromEntries(entries) as Record<AssistantName, AssistantSetup | null>) };
}

/** Why a proposal is refused before it is even shown: what the user approves must be all there is. */
export function findSetupError(setup: SessionSetup): string | undefined {
	// U+200D joins emojis.
	if (typeof setup.guide !== "string" || /[[\p{Cc}\p{Cf}]--[\n\t\u200D]]/v.test(setup.guide)) return "the prompt contains invisible characters";
	const all = assistants();
	for (const name of ASSISTANTS) {
		const { model, effort } = setup[name] ?? { model: null, effort: null };
		if (model !== null && (typeof model !== "string" || !/^[\w .:/()[\]-]{1,100}$/.test(model))) return `the model of ${name} is not a model name`;
		if (effort !== null && !all[name].efforts.includes(effort)) return `the effort of ${name} is unknown`;
	}
	return undefined;
}

/** What changes, one line each; the lines of the prompt from the first to the last different one. */
export function describeChanges(current: SessionSetup, proposed: SessionSetup): string[] {
	const lines: string[] = [];
	if (current.guide !== proposed.guide) {
		const before = current.guide.split("\n");
		const after = proposed.guide.split("\n");
		let start = 0;
		while (start < before.length && start < after.length && before[start] === after[start]) start++;
		let end = 0;
		while (end < before.length - start && end < after.length - start && before.at(-1 - end) === after.at(-1 - end)) end++;
		lines.push(
			`Prompt, from line ${start + 1}:`,
			...before.slice(start, before.length - end).map((line) => `- ${line}`),
			...after.slice(start, after.length - end).map((line) => `+ ${line}`)
		);
	}
	for (const name of ASSISTANTS) {
		const [before, after] = [current[name], proposed[name]];
		if (!before || !after) continue;
		if (before.model !== after.model) lines.push(`${name} model: ${before.model ?? "default"} -> ${after.model ?? "default"}`);
		if (before.effort !== after.effort) lines.push(`${name} effort: ${before.effort ?? "default"} -> ${after.effort ?? "default"}`);
	}
	return lines;
}

/** Writes what changed and returns what the user has to do by hand. <backup>: where the replaced prompt goes. */
export async function applySetup(current: SessionSetup, proposed: SessionSetup, backup: string): Promise<string[]> {
	const all = assistants();
	const warnings: string[] = [];
	if (current.guide !== proposed.guide) {
		if (current.guide) await writeAtomic(backup, `${current.guide}\n`, 0o600);
		await replaceText(guideFile(), `${proposed.guide}\n`, 0o600);
	}
	for (const name of ASSISTANTS) {
		const [before, after] = [current[name], proposed[name]];
		if (!before || !after) continue;
		if (before.model !== after.model || before.effort !== after.effort) await all[name].write(after);
		if (proposed.guide && !(await connectGuide(name, all[name].instructions)))
			warnings.push(`${name} does not read the prompt: ${all[name].instructions} already has your own instructions.`);
	}
	return warnings;
}

/** Has the assistant read the guide; false when its instructions are already something else, left as they are. */
async function connectGuide(name: AssistantName, instructions: string): Promise<boolean> {
	if (name === "claude") {
		const content = await readText(instructions);
		if (!/^@guide\.md\s*$/m.test(content)) await replaceText(instructions, `${content}${content && !content.endsWith("\n") ? "\n" : ""}@guide.md\n`);
		return true;
	}
	if ((await readText(instructions)).trim()) return (await fs.promises.realpath(instructions)) === (await fs.promises.realpath(guideFile()));
	await fs.promises.rm(instructions, { force: true });
	// shortcut: Windows only links files in developer mode, copy the guide there when someone uses this on Windows without it.
	return await fs.promises.symlink(guideFile(), instructions).then(
		() => true,
		() => false
	);
}

const text = (value: unknown): string | null => (typeof value === "string" && value ? value : null);

function set(target: Json, key: string, value: string | null) {
	if (value === null) delete target[key];
	else target[key] = value;
}

async function readText(file: string): Promise<string> {
	return await fs.promises.readFile(file, "utf-8").catch((error: NodeJS.ErrnoException) => {
		if (error.code === "ENOENT") return "";
		throw error;
	});
}

/** Keeps the permissions of the file, and writes behind a link (dotfiles kept in a repository). */
async function replaceText(file: string, content: string, mode?: number): Promise<void> {
	const target = await fs.promises.realpath(file).catch(() => file);
	const existing = await fs.promises.stat(target).catch(() => undefined);
	await writeAtomic(target, content, existing ? existing.mode & 0o777 : mode);
}

/** A file with comments is not JSON: it is never rewritten. */
async function readSettings(file: string): Promise<Json> {
	try {
		return (await readJson<Json>(file)) ?? {};
	} catch (error) {
		throw new Error(`Cannot read ${file}: ${(error as Error).message}`, { cause: error });
	}
}

async function editSettings(file: string, edit: (settings: Json) => void): Promise<void> {
	const settings = await readSettings(file);
	edit(settings);
	await replaceText(file, `${JSON.stringify(settings, null, 2)}\n`);
}

/**
 * The top-level keys are before the first table.
 * shortcut: a line of a multi-line value starting with `[` counts as a table, use a TOML parser if Codex gets such a setting.
 */
function splitToml(content: string): { head: string; tables: string } {
	const index = content.search(/^\s*\[/m);
	return index < 0 ? { head: content, tables: "" } : { head: content.slice(0, index), tables: content.slice(index) };
}

const tomlKey = (key: string) => new RegExp(`^[ \\t]*${key}[ \\t]*=[ \\t]*(?:"([^"\\n]*)"|'([^'\\n]*)').*\\n?`, "m");

function readTomlKey(head: string, key: string): string | null {
	const match = tomlKey(key).exec(head);
	return text(match?.[1] ?? match?.[2]);
}

/** <value> only has the characters of a model name: nothing to escape. */
function writeTomlKey(head: string, key: string, value: string | null): string {
	const line = value === null ? "" : `${key} = "${value}"\n`;
	return tomlKey(key).test(head) ? head.replace(tomlKey(key), () => line) : line + head;
}
