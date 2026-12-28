import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioFileDropzone } from "../forms/FileDropzone";

let unmount: (() => void) | null = null;
afterEach(() => {
  unmount?.();
  unmount = null;
});

function mount(element: React.ReactNode) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => {
    flushSync(() => root.unmount());
    host.remove();
  };
  flushSync(() => root.render(element));
  return host;
}

function dispatchDrop(target: HTMLElement, files: File[]) {
  const event = new Event("drop", { bubbles: true, cancelable: true }) as DragEvent;
  Object.defineProperty(event, "dataTransfer", {
    value: { files, dropEffect: "copy" }
  });
  flushSync(() => target.dispatchEvent(event));
}

describe("StudioFileDropzone", () => {
  it("accepts dropped files, displays file metadata, and allows removing files", () => {
    function Harness() {
      const [files, setFiles] = React.useState<File[]>([]);
      return (
        <StudioFileDropzone
          accept=".json,.zip"
          multiple
          hint="JSON or ZIP exports"
          files={files}
          onFilesChange={setFiles}
        />
      );
    }

    const host = mount(<Harness />);
    const target = host.querySelector<HTMLButtonElement>(".studio-file-dropzone-target")!;
    expect(target.textContent).toContain("Drop files here or click to browse");
    expect(target.textContent).toContain("JSON or ZIP exports");

    const fileA = new File(["{\"name\":\"Order\"}"], "order.json", { type: "application/json" });
    const fileB = new File(["PK"], "bundle.zip", { type: "application/zip" });
    dispatchDrop(target, [fileA, fileB]);

    const items = [...host.querySelectorAll(".studio-file-dropzone-item")];
    expect(items).toHaveLength(2);
    expect(items[0].textContent).toContain("order.json");
    expect(items[1].textContent).toContain("bundle.zip");

    const removeA = host.querySelector<HTMLButtonElement>('button[aria-label="Remove order.json"]')!;
    flushSync(() => removeA.click());
    const remaining = [...host.querySelectorAll(".studio-file-dropzone-item")];
    expect(remaining).toHaveLength(1);
    expect(remaining[0].textContent).toContain("bundle.zip");
  });

  it("rejects files violating accept or maxSizeBytes with an accessible alert", () => {
    const onFilesChange = vi.fn();
    const onReject = vi.fn();
    const host = mount(
      <StudioFileDropzone
        accept=".json"
        maxSizeBytes={10}
        files={[]}
        onFilesChange={onFilesChange}
        onReject={onReject}
      />
    );

    const target = host.querySelector<HTMLButtonElement>(".studio-file-dropzone-target")!;
    dispatchDrop(target, [new File(["hello"], "notes.txt", { type: "text/plain" })]);
    expect(onFilesChange).not.toHaveBeenCalled();
    expect(onReject).toHaveBeenCalledWith([expect.objectContaining({ reason: "type" })]);
    expect(host.querySelector('[role="alert"]')?.textContent).toContain("notes.txt");

    dispatchDrop(target, [new File(["01234567890123456789"], "big.json", { type: "application/json" })]);
    expect(onFilesChange).not.toHaveBeenCalled();
    expect(onReject).toHaveBeenLastCalledWith([expect.objectContaining({ reason: "size" })]);
    expect(host.querySelector('[role="alert"]')?.textContent).toContain("big.json");
  });

  it("replaces the file in single-file mode", () => {
    const onFilesChange = vi.fn();
    const existing = new File(["{}"], "first.json", { type: "application/json" });
    const host = mount(
      <StudioFileDropzone
        accept=".json"
        files={[existing]}
        onFilesChange={onFilesChange}
      />
    );

    const target = host.querySelector<HTMLButtonElement>(".studio-file-dropzone-target")!;
    const replacement = new File(["{\"v\":2}"], "second.json", { type: "application/json" });
    dispatchDrop(target, [replacement]);

    expect(onFilesChange).toHaveBeenCalledWith([replacement]);
  });

  it("picks files through the hidden file input, merges and deduplicates in multiple mode, and restores focus on removal", () => {
    function Harness() {
      const [files, setFiles] = React.useState<File[]>([]);
      return (
        <StudioFileDropzone
          accept=".json,.zip"
          multiple
          files={files}
          onFilesChange={setFiles}
        />
      );
    }

    const host = mount(<Harness />);
    const input = host.querySelector<HTMLInputElement>('input[type="file"]')!;
    const target = host.querySelector<HTMLButtonElement>(".studio-file-dropzone-target")!;
    const fileA = new File(["{\"a\":1}"], "a.json", { type: "application/json", lastModified: 100 });
    const fileB = new File(["{\"b\":2}"], "b.json", { type: "application/json", lastModified: 200 });

    Object.defineProperty(input, "files", { value: [fileA], configurable: true });
    flushSync(() => input.dispatchEvent(new Event("change", { bubbles: true })));
    expect([...host.querySelectorAll(".studio-file-dropzone-item-name")].map(el => el.textContent)).toEqual(["a.json"]);

    // Picking a duplicate alongside a new file keeps existing file once and appends the new file.
    const duplicateA = new File(["{\"a\":1}"], "a.json", { type: "application/json", lastModified: 100 });
    Object.defineProperty(input, "files", { value: [duplicateA, fileB], configurable: true });
    flushSync(() => input.dispatchEvent(new Event("change", { bubbles: true })));
    expect([...host.querySelectorAll(".studio-file-dropzone-item-name")].map(el => el.textContent)).toEqual(["a.json", "b.json"]);

    // Removing the first file restores focus to the next remaining remove button.
    const removeA = host.querySelector<HTMLButtonElement>('button[aria-label="Remove a.json"]')!;
    removeA.focus();
    flushSync(() => removeA.click());
    const removeB = host.querySelector<HTMLButtonElement>('button[aria-label="Remove b.json"]')!;
    expect(document.activeElement).toBe(removeB);

    // Removing the final file restores focus to the dropzone target button.
    flushSync(() => removeB.click());
    expect(host.querySelectorAll(".studio-file-dropzone-item")).toHaveLength(0);
    expect(document.activeElement).toBe(target);
  });

  it("ignores drops, disables the input/target/remove controls when disabled", () => {
    const onFilesChange = vi.fn();
    const existing = new File(["{}"], "existing.json", { type: "application/json" });
    const host = mount(
      <StudioFileDropzone
        accept=".json"
        disabled
        files={[existing]}
        onFilesChange={onFilesChange}
      />
    );

    const input = host.querySelector<HTMLInputElement>('input[type="file"]')!;
    const target = host.querySelector<HTMLButtonElement>(".studio-file-dropzone-target")!;
    const remove = host.querySelector<HTMLButtonElement>('button[aria-label="Remove existing.json"]')!;
    expect(input.disabled).toBe(true);
    expect(target.disabled).toBe(true);
    expect(remove.disabled).toBe(true);

    dispatchDrop(target, [new File(["{\"next\":1}"], "next.json", { type: "application/json" })]);
    flushSync(() => remove.click());
    expect(onFilesChange).not.toHaveBeenCalled();
  });
});
