import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";

// The public styles bring their own light, dark and high-contrast colors.
import "@elsa-workflows/studio-ui/styles.css";
import "@elsa-workflows/studio-code-editor/style.css";
import "@xyflow/react/dist/style.css";
import "@elsa-workflows/studio-workflows/style.css";
import "./app.css";

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>
);
