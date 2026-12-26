import { getDefaultConfig } from "@elyspio/vite-eslint-config";
import { defineConfig } from "vite-plus";

// The local HTTPS certificate is for the dev server only: under the tests and in CI, its download (GitHub API, rate limited) is skipped.
const config = getDefaultConfig({ basePath: import.meta.dirname, port: 3000, useMkcert: !process.env.VITEST && !process.env.CI });

// Aspire injects the API endpoint; the fallback matches the WebApi launch profile.
const apiUrl = process.env.services__api__https__0 ?? "https://localhost:7231";

// Same origin as in production: the API also answers the Hangfire dashboard and the Swagger UI.
const apiPaths = ["/api", "/hangfire", "/swagger", "/openapi"];

// Stands in for Tailscale Serve, with the account of appsettings.Development.json.
const identity = { "Tailscale-User-Login": "dev@localhost" };

export default defineConfig({
	...config,
	// Relative addresses: the API serves the site under the path of App:PublicUrl.
	base: "./",
	// The OpenAPI document is written by the WebApi build and committed as is.
	fmt: { ...config.fmt, ignorePatterns: [...config.fmt.ignorePatterns, "openapi/**"] },
	server: {
		...config.server,
		// The notifications open App:PublicUrl on this exact port. Never silently move to 3001.
		strictPort: true,
		proxy: Object.fromEntries(apiPaths.map((path) => [path, { target: apiUrl, secure: false, headers: identity }])),
	},
	test: {
		environment: "jsdom",
		include: ["tests/**/*.test.{ts,tsx}"],
		setupFiles: ["tests/setup.ts"],
	},
});
