import { runtimeConfig } from "@/config/runtime.config";
import { toApiError } from "@/core/apis/api-error";
import { client } from "@/core/apis/generated/client.gen";

/** Points the generated client at the API and types the failures. */
export function configureApiClient() {
	client.setConfig({ baseUrl: runtimeConfig.endpoints.apiUrl });
	client.interceptors.error.use(toApiError);
}
