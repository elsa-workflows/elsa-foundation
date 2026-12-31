import React from "react";
import { ArrowUpRight, Check, Plus } from "lucide-react";
import type { StudioDashboardWidgetBodyProps } from "@elsa-workflows/studio-sdk";
import { HomeLink } from "./HomeLink";
import { createWorkflowPath } from "./homeData";
import { getStartedSteps, type GetStartedSnapshot, type GetStartedStepId } from "./getStartedSteps";
import { useMayCreateWorkflows } from "./useMayCreateWorkflows";

export const homeDocsLinks = [
  { title: "Try Elsa locally", href: "https://v4.elsaworkflows.io/essentials/quickstart" },
  { title: "Your first workflow", href: "https://v4.elsaworkflows.io/essentials/first-workflow" },
  { title: "Elsa Studio", href: "https://v4.elsaworkflows.io/studio" }
] as const;

export function GetStartedWidget({ snapshot }: StudioDashboardWidgetBodyProps<GetStartedSnapshot, unknown>) {
  const steps = getStartedSteps(snapshot ?? {});
  const current = steps.find(step => !step.done);

  return (
    <div className="home-get-started">
      {steps.length > 1 ? <p>Create it, run it, and see what happened.</p> : null}
      <ol>
        {steps.map((step, index) => (
          <li key={step.id} data-done={step.done ? "true" : undefined} aria-current={step === current ? "step" : undefined}>
            <span className="home-step-number" aria-hidden="true">{step.done ? <Check size={14} /> : index + 1}</span>
            <strong>{step.title}{step.done ? <span className="visually-hidden"> (done)</span> : null}</strong>
            <StepAction id={step.id} hint={step.hint} current={step === current} />
          </li>
        ))}
      </ol>
      <nav aria-labelledby="home-guides-title">
        <strong id="home-guides-title">Guides</strong>
        {homeDocsLinks.map(link => (
          <a key={link.href} href={link.href} target="_blank" rel="noreferrer">{link.title}<ArrowUpRight size={14} aria-hidden="true" /></a>
        ))}
      </nav>
    </div>
  );
}

function StepAction({ id, hint, current }: { id: GetStartedStepId; hint: string; current: boolean }) {
  const mayCreate = useMayCreateWorkflows();
  if (id === "create" && !mayCreate) return <span>Creating a workflow requires workflow design access.</span>;
  if (id === "create") return current
    ? <HomeLink className="studio-button" data-variant="primary" href={createWorkflowPath}><Plus size={15} aria-hidden="true" /> New workflow</HomeLink>
    : <HomeLink href={createWorkflowPath}>Create another</HomeLink>;
  if (id === "run" && current) return <HomeLink className="studio-button" data-variant="primary" href="/workflows/definitions">Open workflows</HomeLink>;
  return <span>{hint}</span>;
}
