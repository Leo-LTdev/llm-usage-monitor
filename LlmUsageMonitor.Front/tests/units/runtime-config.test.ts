import { describe, expect, it } from "vite-plus/test";
import { resolveRuntimeConfig } from "@/config/runtime.config";

const page = { endpoints: { apiUrl: "https://localhost:3000" } };

describe("runtime configuration", () => {
	it("shows the version served by the API, a development build otherwise", () => {
		expect(resolveRuntimeConfig({ ...page, version: "1.2.0" }).config.version).toBe("1.2.0");
		expect(resolveRuntimeConfig(page).config.version).toBe("0.0.0-dev");
	});

	it("lists the missing entry instead of guessing it", () => {
		expect(resolveRuntimeConfig(page).missing).toEqual([]);
		expect(resolveRuntimeConfig(undefined).missing).toEqual(["endpoints.apiUrl"]);
	});
});
