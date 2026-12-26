import "reflect-metadata";
import "./types/global.d.ts";
import "./index.css";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "@/view/App";
import { reloadOnStaleChunk } from "@/core/helpers/stale-chunk.helpers";

reloadOnStaleChunk();

createRoot(document.getElementById("root")!).render(
	<StrictMode>
		<App />
	</StrictMode>
);
