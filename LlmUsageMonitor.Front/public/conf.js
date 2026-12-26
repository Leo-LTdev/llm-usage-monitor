// Runtime configuration of the development server, loaded before the application. In production the API serves its own
// version of this file.
window["llm-usage-monitor"] ??= {};

window["llm-usage-monitor"].config = {
	endpoints: {
		apiUrl: window.location.origin,
	},
};
