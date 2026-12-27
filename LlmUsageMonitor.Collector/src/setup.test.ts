import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, describe, expect, it, vi } from "vite-plus/test";
import { applySetup, describeChanges, findSetupError, readSetup, type SessionSetup } from "./setup";

let home: string;
const file = (name: string) => path.join(home, name);
const read = (name: string) => fs.readFileSync(file(name), "utf-8");
const write = (name: string, content: string) => {
	fs.mkdirSync(path.dirname(file(name)), { recursive: true });
	fs.writeFileSync(file(name), content);
};
const change = async (edit: Partial<SessionSetup>) => {
	const current = await readSetup();
	return await applySetup(current, { ...current, ...edit }, file("backup.md"));
};

beforeEach(() => {
	home = fs.mkdtempSync(path.join(os.tmpdir(), "llm-usage-setup-"));
	for (const name of ["CLAUDE_CONFIG_DIR", "CODEX_HOME", "COPILOT_HOME"]) vi.stubEnv(name, "");
	vi.spyOn(os, "homedir").mockReturnValue(home);
});

afterEach(() => {
	vi.unstubAllEnvs();
	vi.restoreAllMocks();
	fs.rmSync(home, { recursive: true, force: true });
});

describe("setup of the sessions", () => {
	it("reads what each installed assistant uses", async () => {
		write(".claude/guide.md", "# Rules\n");
		write(".claude/settings.json", JSON.stringify({ model: "claude-opus-5-6", modelSettings: { "claude-opus-5-6": { effortLevel: "high" } } }));
		write(".codex/config.toml", 'model = "gpt-6"\nmodel_reasoning_effort = \'low\'\n\n[profiles.other]\nmodel = "not this one"\n');

		expect(await readSetup()).toEqual({
			guide: "# Rules",
			claude: { model: "claude-opus-5-6", effort: "high" },
			codex: { model: "gpt-6", effort: "low" },
			copilot: null,
			gemini: null,
		});
	});

	it("writes the prompt, has every assistant read it and keeps the previous one", async () => {
		write(".claude/guide.md", "# Old\n");
		write(".claude/CLAUDE.md", "@RTK.md");
		write(".copilot/config.json", "{}");
		write(".codex/AGENTS.md", "My own instructions\n");

		const warnings = await change({ guide: "# New" });

		expect(read(".claude/guide.md")).toBe("# New\n");
		expect(read(".claude/CLAUDE.md")).toBe("@RTK.md\n@guide.md\n");
		expect(read(".copilot/copilot-instructions.md")).toBe("# New\n");
		expect(read(".codex/AGENTS.md")).toBe("My own instructions\n");
		expect(warnings).toEqual([expect.stringContaining("codex does not read the prompt")]);
		expect(read("backup.md")).toBe("# Old\n");

		await change({ guide: "# Newer" });
		expect(read(".claude/CLAUDE.md")).toBe("@RTK.md\n@guide.md\n");
		expect(read(".copilot/copilot-instructions.md")).toBe("# Newer\n");
	});

	it("changes the model and the effort without touching the other settings", async () => {
		write(".claude/settings.json", JSON.stringify({ theme: "dark", modelSettings: { "claude-haiku-5-5": { effortLevel: "low" } } }));
		fs.chmodSync(file(".claude/settings.json"), 0o600);
		write(".codex/config.toml", '# Mine\napproval = "never"\n\n[profiles.other]\nmodel = "other"\n');
		write(".copilot/config.json", "{}");
		write(".gemini/projects.json", "{}");

		await change({
			claude: { model: "claude-opus-5-6", effort: "xhigh" },
			codex: { model: "gpt-6", effort: "ultra" },
			copilot: { model: "auto", effort: "max" },
			gemini: { model: "Gemini 4 Pro (High)", effort: null },
		});

		expect(JSON.parse(read(".claude/settings.json"))).toEqual({
			theme: "dark",
			model: "claude-opus-5-6",
			modelSettings: { "claude-haiku-5-5": { effortLevel: "low" }, "claude-opus-5-6": { effortLevel: "xhigh" } },
		});
		expect(fs.statSync(file(".claude/settings.json")).mode & 0o777).toBe(0o600);
		expect(read(".codex/config.toml")).toBe('model = "gpt-6"\nmodel_reasoning_effort = "ultra"\n# Mine\napproval = "never"\n\n[profiles.other]\nmodel = "other"\n');
		expect(JSON.parse(read(".copilot/settings.json"))).toEqual({ model: "auto", effortLevel: "max" });
		expect(JSON.parse(read(".gemini/antigravity-cli/settings.json"))).toEqual({ model: "Gemini 4 Pro (High)" });
		expect(fs.existsSync(file(".claude/guide.md"))).toBe(false);

		await change({ claude: { model: "claude-opus-5-6", effort: null }, codex: { model: null, effort: null } });
		expect(await readSetup()).toMatchObject({ claude: { model: "claude-opus-5-6", effort: null }, codex: { model: null, effort: null } });
		expect(read(".codex/config.toml")).toBe('# Mine\napproval = "never"\n\n[profiles.other]\nmodel = "other"\n');
	});

	it("leaves a level the monitor does not know", async () => {
		write(".copilot/settings.json", JSON.stringify({ model: "auto", effortLevel: "minimal" }));

		expect((await readSetup()).copilot).toEqual({ model: "auto", effort: null });
		await change({ guide: "# New" });
		expect(JSON.parse(read(".copilot/settings.json"))).toEqual({ model: "auto", effortLevel: "minimal" });
	});

	it("never rewrites a settings file it cannot read", async () => {
		write(".claude/settings.json", '{ // mine\n"theme": "dark" }');

		await expect(readSetup()).rejects.toThrow("settings.json");
		expect(read(".claude/settings.json")).toContain("// mine");
	});

	const none = { claude: null, codex: null, copilot: null, gemini: null };

	it.each([
		["right-to-left text", { ...none, guide: "a \u202E b" }],
		["zero-width text", { ...none, guide: "a\u200Bb" }],
		["terminal codes", { ...none, guide: "\u001B[2K" }],
		["a model that closes the TOML value", { ...none, guide: "", codex: { model: 'a"\nnotify = ["x"]', effort: null } }],
		["an effort that does not exist", { ...none, guide: "", gemini: { model: null, effort: "low" } }],
	])("refuses %s", (_, setup) => {
		expect(findSetupError(setup)).toBeDefined();
	});

	it("accepts accents, emojis and tabs", () => {
		expect(findSetupError({ ...none, guide: "Règle n° 1 :\n\t✅ 👩‍💻 « oui »", claude: { model: "claude-opus-5-6", effort: "high" } })).toBeUndefined();
	});

	it("shows every line that changes, and only those", () => {
		const current: SessionSetup = { ...none, guide: "a\nb\nc\nd", claude: { model: null, effort: null } };

		expect(describeChanges(current, { ...current, guide: "a\nB\nc2\nd", claude: { model: "claude-opus-5-6", effort: "high" }, codex: { model: "x", effort: null } })).toEqual([
			"Prompt, from line 2:",
			"- b",
			"- c",
			"+ B",
			"+ c2",
			"claude model: default -> claude-opus-5-6",
			"claude effort: default -> high",
		]);
		expect(describeChanges(current, { ...current, guide: "a\nb\nb\nc\nd" })).toEqual(["Prompt, from line 3:", "+ b"]);
	});
});
