import React from "react";
import { createNotificationController, createEndpointContext } from "@elsa-workflows/studio-sdk";
import { dialogs } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/dialogs";
import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/DialogHost";
import { ToastHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/ToastHost";
import { ConnectionsPage } from "../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/ConnectionsPage";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/styles.css";

const notifications = createNotificationController();
const context = createEndpointContext(new URLSearchParams(window.location.search).get("backend") || window.location.origin);

export function ConnectionsFixture() {
  return <main><ConnectionsPage context={context} dialogs={dialogs} notifications={notifications.api} /><ToastHost controller={notifications} navigate={() => {}} /><DialogHost /></main>;
}
