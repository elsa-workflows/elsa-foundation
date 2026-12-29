import React, { useId, useLayoutEffect, useRef, useState } from "react";
import { FileText, Upload, X } from "lucide-react";
import { StudioIconButton } from "./Button";
import "./FileDropzone.css";

export interface StudioFileDropzoneRejection {
  file: File;
  reason: "size" | "type";
}

export interface StudioFileDropzoneProps {
  accept?: string;
  multiple?: boolean;
  maxSizeBytes?: number;
  files: readonly File[];
  onFilesChange(files: File[]): void;
  hint?: React.ReactNode;
  disabled?: boolean;
  label?: string;
  className?: string;
  onReject?(rejected: StudioFileDropzoneRejection[]): void;
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  const kb = bytes / 1024;
  if (kb < 1024) return `${kb < 10 ? kb.toFixed(1) : Math.round(kb)} KB`;
  const mb = kb / 1024;
  return `${mb < 10 ? mb.toFixed(1) : Math.round(mb)} MB`;
}

function matchesAccept(file: File, accept: string | undefined): boolean {
  if (!accept || !accept.trim()) return true;
  const tokens = accept.split(",").map(token => token.trim().toLowerCase()).filter(Boolean);
  if (tokens.length === 0) return true;
  const fileName = file.name.toLowerCase();
  const fileType = (file.type || "").toLowerCase();

  return tokens.some(token => {
    if (token === "*/*") return true;
    if (token.startsWith(".")) return fileName.endsWith(token);
    if (token.endsWith("/*")) {
      const prefix = token.slice(0, -1);
      return fileType.startsWith(prefix);
    }
    return fileType === token;
  });
}

function fileKey(file: File): string {
  return `${file.name}::${file.size}::${file.lastModified}`;
}

/**
 * Tactile drag-and-drop and click-to-browse file picker with accept/size validation
 * and removable file summary rows.
 */
export function StudioFileDropzone({
  accept,
  multiple = false,
  maxSizeBytes,
  files,
  onFilesChange,
  hint,
  disabled = false,
  label,
  className,
  onReject
}: StudioFileDropzoneProps) {
  const hintId = useId();
  const inputRef = useRef<HTMLInputElement | null>(null);
  const targetRef = useRef<HTMLButtonElement | null>(null);
  const removeButtonRefs = useRef<(HTMLButtonElement | null)[]>([]);
  const pendingFocusIndexRef = useRef<number | null>(null);
  const dragDepthRef = useRef(0);
  const [dragging, setDragging] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  removeButtonRefs.current.length = files.length;

  useLayoutEffect(() => {
    const nextFocus = pendingFocusIndexRef.current;
    if (nextFocus === null) return;
    pendingFocusIndexRef.current = null;
    if (nextFocus < 0 || files.length === 0) {
      targetRef.current?.focus();
    } else {
      const clamped = Math.min(nextFocus, files.length - 1);
      (removeButtonRefs.current[clamped] ?? targetRef.current)?.focus();
    }
  }, [files]);

  const defaultLabel = multiple ? "Drop files here or click to browse" : "Drop a file here or click to browse";

  function ingestFiles(incoming: File[]) {
    if (disabled || incoming.length === 0) return;

    const accepted: File[] = [];
    const rejected: StudioFileDropzoneRejection[] = [];

    for (const file of incoming) {
      if (!matchesAccept(file, accept)) {
        rejected.push({ file, reason: "type" });
        continue;
      }
      if (maxSizeBytes !== undefined && file.size > maxSizeBytes) {
        rejected.push({ file, reason: "size" });
        continue;
      }
      accepted.push(file);
    }

    if (rejected.length > 0) {
      onReject?.(rejected);
      const first = rejected[0];
      if (first.reason === "size" && maxSizeBytes !== undefined) {
        setErrorMessage(`"${first.file.name}" exceeds the maximum size of ${formatBytes(maxSizeBytes)}.`);
      } else {
        setErrorMessage(`"${first.file.name}" is not an accepted file type${accept ? ` (${accept})` : ""}.`);
      }
    } else {
      setErrorMessage(null);
    }

    if (accepted.length === 0) return;

    if (!multiple) {
      onFilesChange([accepted[0]]);
      return;
    }

    const seen = new Set(files.map(fileKey));
    const merged = [...files];
    for (const file of accepted) {
      const key = fileKey(file);
      if (!seen.has(key)) {
        seen.add(key);
        merged.push(file);
      }
    }
    onFilesChange(merged);
  }

  function removeFile(index: number) {
    if (disabled) return;
    setErrorMessage(null);
    pendingFocusIndexRef.current = files.length <= 1 ? -1 : Math.min(index, files.length - 2);
    onFilesChange(files.filter((_, current) => current !== index));
  }

  return (
    <div className={["studio-file-dropzone", className].filter(Boolean).join(" ")}>
      <input
        ref={inputRef}
        type="file"
        accept={accept}
        multiple={multiple}
        disabled={disabled}
        className="studio-file-dropzone-input"
        tabIndex={-1}
        aria-hidden="true"
        onChange={event => {
          const picked = Array.from(event.currentTarget.files ?? []);
          ingestFiles(picked);
          event.currentTarget.value = "";
        }}
      />

      <button
        ref={targetRef}
        type="button"
        className="studio-file-dropzone-target"
        data-dragging={dragging ? "true" : undefined}
        disabled={disabled}
        aria-describedby={hint ? hintId : undefined}
        onClick={() => inputRef.current?.click()}
        onDragEnter={event => {
          if (disabled) return;
          event.preventDefault();
          dragDepthRef.current += 1;
          setDragging(true);
        }}
        onDragOver={event => {
          if (disabled) return;
          event.preventDefault();
          event.dataTransfer.dropEffect = "copy";
          if (!dragging) setDragging(true);
        }}
        onDragLeave={event => {
          if (disabled) return;
          event.preventDefault();
          dragDepthRef.current = Math.max(0, dragDepthRef.current - 1);
          if (dragDepthRef.current === 0) setDragging(false);
        }}
        onDrop={event => {
          if (disabled) return;
          event.preventDefault();
          dragDepthRef.current = 0;
          setDragging(false);
          ingestFiles(Array.from(event.dataTransfer.files ?? []));
        }}
      >
        <span className="studio-file-dropzone-icon" aria-hidden="true">
          <Upload size={18} />
        </span>
        <span className="studio-file-dropzone-label">{label ?? defaultLabel}</span>
        {hint ? (
          <span id={hintId} className="studio-file-dropzone-hint">{hint}</span>
        ) : null}
      </button>

      {errorMessage ? (
        <p className="studio-file-dropzone-error" role="alert">{errorMessage}</p>
      ) : null}

      {files.length > 0 ? (
        <ul className="studio-file-dropzone-list" aria-label="Selected files">
          {files.map((file, index) => (
            <li key={fileKey(file)} className="studio-file-dropzone-item">
              <FileText size={15} className="studio-file-dropzone-item-icon" aria-hidden="true" />
              <span className="studio-file-dropzone-item-name" title={file.name}>{file.name}</span>
              <span className="studio-file-dropzone-item-size">{formatBytes(file.size)}</span>
              <StudioIconButton
                ref={element => { removeButtonRefs.current[index] = element; }}
                variant="ghost"
                size="sm"
                aria-label={`Remove ${file.name}`}
                disabled={disabled}
                onClick={() => removeFile(index)}
              >
                <X size={14} />
              </StudioIconButton>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}
