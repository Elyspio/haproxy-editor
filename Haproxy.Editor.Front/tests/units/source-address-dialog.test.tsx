import { useState } from "react";
import { cleanup, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it } from "vite-plus/test";
import { SourceAddressField } from "@components/management/SourceAddressDialog";

function FieldHarness({ initial }: Readonly<{ initial: string | null }>) {
	const [value, setValue] = useState<string | null>(initial);

	return (
		<>
			<SourceAddressField aclName="internal_net" value={value} onChange={setValue} />
			<output data-testid="value">{value ?? ""}</output>
		</>
	);
}

describe("SourceAddressField", () => {
	afterEach(cleanup);

	it("adds a new range to an existing source ACL", async () => {
		const user = userEvent.setup();
		render(<FieldHarness initial="10.0.1.0/24 10.0.10.0/24" />);

		await user.click(screen.getByRole("button", { name: "Manage addresses" }));
		const dialog = screen.getByRole("dialog");
		await user.type(within(dialog).getByLabelText("IP address or range"), "192.168.50.0/24{Enter}");

		expect(within(dialog).getByText("192.168.50.0/24")).toBeTruthy();
		await user.click(within(dialog).getByRole("button", { name: "Apply changes" }));

		expect(screen.getByTestId("value").textContent).toBe("10.0.1.0/24 10.0.10.0/24 192.168.50.0/24");
	});

	it("keeps invalid input in the field and explains the problem", async () => {
		const user = userEvent.setup();
		render(<FieldHarness initial="10.0.1.0/24" />);

		await user.click(screen.getByRole("button", { name: "Manage addresses" }));
		const dialog = screen.getByRole("dialog");
		const input = within(dialog).getByLabelText("IP address or range");
		await user.type(input, "10.0.300.0/24{Enter}");

		expect(within(dialog).getByText(/is not an IP address or range/)).toBeTruthy();
		expect((input as HTMLInputElement).value).toBe("10.0.300.0/24");
	});

	it("adds pending input when applying and removes entries", async () => {
		const user = userEvent.setup();
		render(<FieldHarness initial="10.0.1.0/24 10.0.10.0/24" />);

		await user.click(screen.getByRole("button", { name: "Manage addresses" }));
		const dialog = screen.getByRole("dialog");
		await user.click(within(dialog).getByRole("button", { name: "Remove 10.0.1.0/24" }));
		await user.type(within(dialog).getByLabelText("IP address or range"), "172.16.0.0/12, 10.9.9.9");
		await user.click(within(dialog).getByRole("button", { name: "Apply changes" }));

		expect(screen.getByTestId("value").textContent).toBe("10.0.10.0/24 172.16.0.0/12 10.9.9.9");
	});
});
