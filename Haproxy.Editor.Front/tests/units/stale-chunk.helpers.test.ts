import { afterEach, beforeEach, describe, expect, it, vi } from "vite-plus/test";
import { reloadOnStaleChunk } from "@/core/helpers/stale-chunk.helpers";

describe("reloadOnStaleChunk", () => {
	const reload = vi.fn();
	let stop: () => void;

	beforeEach(() => {
		vi.useFakeTimers();
		sessionStorage.clear();
		reload.mockClear();
		stop = reloadOnStaleChunk(reload);
	});

	afterEach(() => {
		stop();
		vi.useRealTimers();
	});

	it("reloads the page when a chunk of another version is missing", () => {
		window.dispatchEvent(new Event("vite:preloadError"));
		vi.advanceTimersByTime(0);

		expect(reload).toHaveBeenCalledTimes(1);
	});

	it("waits before reloading again while the chunk is still missing", () => {
		window.dispatchEvent(new Event("vite:preloadError"));
		vi.advanceTimersByTime(0);
		window.dispatchEvent(new Event("vite:preloadError"));

		vi.advanceTimersByTime(4_999);
		expect(reload).toHaveBeenCalledTimes(1);
		vi.advanceTimersByTime(1);
		expect(reload).toHaveBeenCalledTimes(2);
	});
});
