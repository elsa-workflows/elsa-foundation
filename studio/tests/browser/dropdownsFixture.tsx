import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { StudioField } from "@elsa-workflows/studio-ui";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import { setAppearanceMode, type AppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const query = new URLSearchParams(location.search);
setAppearanceMode((query.get("appearance") ?? "light") as AppearanceMode);

function DropdownsFixture() {
  const [target, setTarget] = useState("");
  return <main style={{ maxWidth: 960, margin: "0 auto", padding: 24, display: "grid", gap: 24 }}>
    <h1>Dropdowns</h1>
    <section aria-label="Activity outputs" style={{ maxWidth: 360 }}>
      <h2>Request</h2>
      <StudioField label="Output"><select value={target} onChange={event => setTarget(event.target.value)}>
        <option value="">Choose an output</option><option value="request">Request</option><option value="payload">Payload</option>
      </select></StudioField>
    </section>
    <section aria-label="Settings" style={{ display: "grid", gap: 12, maxWidth: 360 }}>
      <label>Response mode<select aria-label="Response mode" defaultValue="sync"><option value="sync">Wait for workflow response</option><option value="async">Accept and run in background</option></select></label>
    </section>
    <section aria-label="Toolbar" className="wf-toolbar-field" style={{ maxWidth: 360 }}>
      <label>Page size<select aria-label="Page size" defaultValue="25"><option>25</option><option>50</option><option>100</option></select></label>
    </section>
    <label>Unavailable<select aria-label="Unavailable" disabled><option>Loading options…</option></select></label>
    <label>Choose several<select aria-label="Choose several" multiple defaultValue={["Request"]}><option>Request</option><option>Payload</option></select></label>
    <label dir="rtl">Right to left<select aria-label="Right to left"><option>Request</option><option>Payload</option></select></label>
  </main>;
}

createRoot(document.getElementById("root")!).render(<DropdownsFixture />);
