import path from "node:path";
import { readJson, writeJsonAtomic } from "../files";
import { isSecureUrl } from "../secure-fetch";

export const CONFIG_KEYS = ["apiBaseUrl", "machineName"] as const;
export type ConfigKey = (typeof CONFIG_KEYS)[number];
export type CliConfig = Record<ConfigKey, string>;

export const DEFAULT_CONFIG: CliConfig = {
	/** Empty until it is set: the Tailscale address of the monitor, never written in this public repository. */
	apiBaseUrl: "",
	/** Empty: the hostname. */
	machineName: "",
};

const configFile = (dataDir: string) => path.join(dataDir, "config.json");

export const isConfigKey = (key: string): key is ConfigKey => (CONFIG_KEYS as readonly string[]).includes(key);

/** The defaults overridden by `config.json`. */
export async function loadConfig(dataDir: string): Promise<{ config: CliConfig; overrides: Partial<CliConfig> }> {
	const overrides = (await readJson<Partial<CliConfig>>(configFile(dataDir))) ?? {};
	const known = Object.fromEntries(Object.entries(overrides).filter(([key, value]) => isConfigKey(key) && typeof value === "string")) as Partial<CliConfig>;
	return { config: { ...DEFAULT_CONFIG, ...known }, overrides: known };
}

/** Sets a value, or removes the override when `value` is undefined. */
export async function setConfigValue(dataDir: string, key: ConfigKey, value: string | undefined): Promise<void> {
	if (value !== undefined && key === "apiBaseUrl" && !isSecureUrl(value)) throw new Error(`${key} must be an https URL (http: this machine only)`);
	const { overrides } = await loadConfig(dataDir);
	if (value === undefined) delete overrides[key];
	else overrides[key] = value.trim();
	await writeJsonAtomic(configFile(dataDir), overrides);
}
