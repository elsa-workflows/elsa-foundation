import React from "react";
import elsaLogo from "../assets/images/icon.png";
import { useStudioTheme } from "./appearance";
import { getStudioBranding, safeBrandUrl } from "./runtime";

/** The theme's logo, else the host's, else the Elsa logo, which also replaces one that fails to load. */
export function StudioLogo() {
  const url = safeBrandUrl(useStudioTheme().logoUrl) ?? getStudioBranding().logoUrl ?? elsaLogo;
  return <img src={url} alt="" onError={event => { event.currentTarget.onerror = null; event.currentTarget.src = elsaLogo; }} />;
}
