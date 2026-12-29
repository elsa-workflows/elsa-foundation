import { createRoot } from "react-dom/client";
import { DisclosureFixturePage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/DisclosureFixturePage";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

setAppearanceMode(new URLSearchParams(window.location.search).get("mode") === "dark" ? "dark" : "light");

createRoot(document.getElementById("root")!).render(<DisclosureFixturePage title="Disclosure kit" />);
