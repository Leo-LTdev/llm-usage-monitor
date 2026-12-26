import { act, render, screen } from "@testing-library/react";
import { describe, expect, it } from "vite-plus/test";
import { toApiError } from "@/core/apis/api-error";
import { ProtectedRoute } from "@components/auth/ProtectedRoute";

const renderProtected = () =>
	render(
		<ProtectedRoute>
			<p>Protected content</p>
		</ProtectedRoute>
	);

const fail = (status: number) => act(() => void toApiError({ title: "failure" }, new Response(null, { status })));

describe("ProtectedRoute", () => {
	it("shows the page without any sign-in: Tailscale carries the account", () => {
		renderProtected();

		expect(screen.getByText("Protected content")).toBeTruthy();
	});

	it.each([
		[401, /carries no Tailscale account/],
		[403, /not the one of the monitor/],
	])("replaces the page when the API answers %i", (status, explanation) => {
		renderProtected();

		fail(status);

		expect(screen.getByRole("heading", { name: "Access denied" })).toBeTruthy();
		expect(screen.getByText(explanation)).toBeTruthy();
		expect(screen.getByRole("button", { name: "Try again" })).toBeTruthy();
		expect(screen.queryByText("Protected content")).toBeNull();
	});

	it("ignores the other API failures", () => {
		renderProtected();

		fail(500);

		expect(screen.getByText("Protected content")).toBeTruthy();
	});
});
