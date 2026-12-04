import { initTheme } from "@enterpriseforms/app-runtime";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./app/App";
import "./app/styles.css";

const container = document.getElementById("root");
if (!container) {
  throw new Error("Root element #root is missing from index.html");
}

// C16: the stored Light / Dark / System choice is applied before the first render.
initTheme();

createRoot(container).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
