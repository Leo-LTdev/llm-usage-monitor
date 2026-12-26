export type RuntimeConfig = {
	/** Version of the running build, `0.0.0-dev` outside a release. */
	version: string;
	endpoints: {
		/** Base URL of the API, without the `/api` prefix carried by every route. */
		apiUrl: string;
	};
};

/** What `/conf.js` sets. */
export type PageConfig = { version?: string; endpoints?: Partial<RuntimeConfig["endpoints"]> };

/** `/conf.js` values. Nothing is guessed: a missing entry is listed in `missing`, and the application shows it instead of starting. */
export function resolveRuntimeConfig(page: PageConfig | undefined): { config: RuntimeConfig; missing: string[] } {
	const config: RuntimeConfig = {
		version: page?.version || "0.0.0-dev",
		endpoints: { apiUrl: page?.endpoints?.apiUrl ?? "" },
	};
	return { config, missing: config.endpoints.apiUrl.trim() ? [] : ["endpoints.apiUrl"] };
}

const resolved = resolveRuntimeConfig(window["llm-usage-monitor"]?.config);

export const runtimeConfig: RuntimeConfig = resolved.config;

/** Entries missing from the runtime configuration; empty when the application can start. */
export const missingRuntimeConfig: string[] = resolved.missing;
