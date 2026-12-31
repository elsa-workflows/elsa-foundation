import React from "react";
import { createRoot } from "react-dom/client";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "./fixture.css";
import { DecisionGridFixture, DecisionPageFixture } from "./decisionGridFixture";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const query = new URLSearchParams(window.location.search);
setAppearanceMode(query.get("theme") === "dark" ? "dark" : "light");

const root = createRoot(document.getElementById("root")!);
root.render(["full", "collection"].includes(query.get("page") ?? "") ? <DecisionPageFixture /> : <DecisionGridFixture />);