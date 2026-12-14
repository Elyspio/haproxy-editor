import { expect, test, type Page } from "@playwright/test";
import { configPreview, save, signIn } from "./workspace";

/**
 * A `src` ACL holds a space-separated list of addresses. The editor manages that list in a dialog, and the saved list
 * must come back from HAProxy unchanged.
 */
test.describe.configure({ mode: "serial" });

const screenshotDirectory = process.env.PLAYWRIGHT_SCREENSHOT_DIR;

async function openAcl(page: Page, frontendName: string, aclName: string) {
	await expect(async () => {
		await page.goto(`/workspace?section=acl&frontend=${frontendName}&acl=${aclName}`);
		await expect(page.getByLabel("Name", { exact: true })).toHaveValue(aclName, { timeout: 10_000 });
	}).toPass({ timeout: 120_000 });
}

test.beforeEach(async ({ page }) => {
	await signIn(page);
	await openAcl(page, "fg_postgres", "internal_net");
});

test("adds a range to a source ACL through the address dialog", async ({ page }) => {
	await page.getByRole("button", { name: "Manage addresses" }).click();
	const dialog = page.getByRole("dialog");
	await expect(dialog.getByText("10.0.10.0/24", { exact: true })).toBeVisible();

	await dialog.getByLabel("IP address or range").fill("192.168.50.0/24, 10.0.1.7/24, 10.0.1.128/25");
	await dialog.getByRole("button", { name: "Add", exact: true }).click();
	await expect(dialog.getByText("192.168.50.0/24", { exact: true })).toBeVisible();
	await expect(dialog.getByText("Same range as 10.0.1.0/24.")).toBeVisible();
	await expect(dialog.getByText("Already inside 10.0.1.0/24.")).toBeVisible();

	if (screenshotDirectory) {
		await page.waitForTimeout(600);
		await dialog.screenshot({ path: `${screenshotDirectory}/acl-source-dialog.png` });
	}

	await dialog.getByRole("button", { name: "Remove 10.0.1.7/24" }).click();
	await dialog.getByRole("button", { name: "Remove 10.0.1.128/25" }).click();
	await dialog.getByRole("button", { name: "Apply changes" }).click();
	await expect(dialog).toBeHidden();

	const sourceField = page.getByRole("group", { name: "Source addresses" });
	await expect(sourceField.getByRole("button", { name: "192.168.50.0/24" })).toBeVisible();
	if (screenshotDirectory) {
		await page.screenshot({ path: `${screenshotDirectory}/acl-source-editor.png` });
	}

	await save(page);

	// The frontend preview is built from the configuration re-read from HAProxy, so the new range must have survived it.
	await expect(async () => {
		await page.goto("/workspace?section=frontend&frontend=fg_postgres");
		await expect(configPreview(page)).toContainText("acl internal_net src 10.0.1.0/24 10.0.10.0/24 192.168.50.0/24", { timeout: 10_000 });
	}).toPass({ timeout: 120_000 });
});

test("keeps spaces typed into a free-text ACL value", async ({ page }) => {
	await page.getByRole("combobox", { name: "ACL Kind" }).click();
	await page.getByRole("option", { name: "Custom" }).click();

	const valueField = page.getByLabel("Value", { exact: true });
	await valueField.fill("");
	await valueField.pressSequentially("10.0.1.0/24 10.0.20.0/24");
	await expect(valueField).toHaveValue("10.0.1.0/24 10.0.20.0/24");
});
