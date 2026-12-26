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

	it("schedules one reload when several chunks are missing at once", () => {
		window.dispatchEvent(new Event("vite:preloadError"));
		window.dispatchEvent(new Event("vite:preloadError"));
		vi.advanceTimersByTime(60_000);

		expect(reload).toHaveBeenCalledTimes(1);
	});

	it("gives up when the chunk stays missing, and starts again after a quiet minute", () => {
		for (let failure = 0; failure < 20; failure++) {
			window.dispatchEvent(new Event("vite:preloadError"));
			vi.advanceTimersByTime(5_000);
		}
		expect(reload).toHaveBeenCalledTimes(10);

		vi.advanceTimersByTime(60_000);
		window.dispatchEvent(new Event("vite:preloadError"));
		vi.advanceTimersByTime(0);
		expect(reload).toHaveBeenCalledTimes(11);
	});
});
