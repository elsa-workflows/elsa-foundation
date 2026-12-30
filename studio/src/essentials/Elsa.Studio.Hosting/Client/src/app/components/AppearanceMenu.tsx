import React, { useId } from "react";
import * as DropdownMenu from "@radix-ui/react-dropdown-menu";
import { Check, SunMoon } from "lucide-react";
import { appearanceModeLabels, appearanceModes, setAppearanceMode, setStudioTheme, themePreview, useAppearanceMode, useStudioTheme, type AppearanceMode } from "../appearance";
import { getStudioThemes } from "../themes";
import "./ShellMenu.css";

/** The mode and the theme, one click away on every screen. Settings › Appearance has the same choices with previews. */
export function AppearanceMenu() {
  const mode = useAppearanceMode();
  const theme = useStudioTheme();
  const themes = getStudioThemes();

  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger asChild>
        <button type="button" className="appearance-menu-button" aria-label="Appearance" title="Appearance"><SunMoon size={18} aria-hidden="true" /></button>
      </DropdownMenu.Trigger>
      <DropdownMenu.Portal>
        <DropdownMenu.Content className="shell-menu-content" align="end" sideOffset={8} collisionPadding={8}>
          <ChoiceGroup label="Mode" value={mode} onChange={value => setAppearanceMode(value as AppearanceMode)}
            options={appearanceModes.map(value => ({ value, label: appearanceModeLabels[value] }))} />
          {themes.length > 1 && <>
            <DropdownMenu.Separator className="shell-menu-separator" />
            <ChoiceGroup label="Theme" value={theme.id} onChange={setStudioTheme}
              options={themes.map(option => ({ value: option.id, label: option.name, swatch: <span className="shell-menu-swatch" aria-hidden="true" {...themePreview("light", option)} /> }))} />
          </>}
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

function ChoiceGroup({ label, value, onChange, options }: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  options: { value: string; label: string; swatch?: React.ReactNode }[];
}) {
  const labelId = useId();
  return (
    <DropdownMenu.RadioGroup aria-labelledby={labelId} value={value} onValueChange={onChange}>
      <DropdownMenu.Label id={labelId} className="shell-menu-label shell-menu-label-caption">{label}</DropdownMenu.Label>
      {options.map(option => (
        // Stay open, so the choices can be compared.
        <DropdownMenu.RadioItem key={option.value} className="shell-menu-item" value={option.value} onSelect={event => event.preventDefault()}>
          <span className="shell-menu-check"><DropdownMenu.ItemIndicator asChild><Check size={16} aria-hidden="true" /></DropdownMenu.ItemIndicator></span>
          <span>{option.label}</span>
          {option.swatch}
        </DropdownMenu.RadioItem>
      ))}
    </DropdownMenu.RadioGroup>
  );
}
