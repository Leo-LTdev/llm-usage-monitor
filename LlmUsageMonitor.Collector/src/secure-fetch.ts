const LOOPBACK_HOSTS = new Set(["localhost", "127.0.0.1", "[::1]"]);

/** https, or http to this machine only (development). */
export function isSecureUrl(value: string): boolean {
	const url = URL.parse(value);
	return url?.protocol === "https:" || (url?.protocol === "http:" && LOOPBACK_HOSTS.has(url.hostname));
}

/**
 * The only way out for the usage: checked on each request, whatever wrote the URL (a settings file of an earlier version). A redirection is an error: it could lead to plain http.
 */
export async function secureFetch(url: string, init?: RequestInit): Promise<Response> {
	if (!isSecureUrl(url)) throw new Error(`${url} is refused: the usage is only sent over https`);
	return await fetch(url, { ...init, redirect: "error" });
}
