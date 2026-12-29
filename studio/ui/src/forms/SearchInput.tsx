import React from "react";

/** Search field with a decorative icon. `type=search` keeps its role as a search box. */
export const StudioSearchInput = React.forwardRef<HTMLInputElement, React.InputHTMLAttributes<HTMLInputElement>>(
  function StudioSearchInput({ className, ...rest }, ref) {
    return (
      <div className={className ? `studio-search ${className}` : "studio-search"}>
        <svg className="studio-search-icon" viewBox="0 0 16 16" aria-hidden="true" focusable="false">
          <circle cx="7" cy="7" r="4.5" fill="none" stroke="currentColor" strokeWidth="1.5" />
          <line x1="10.5" y1="10.5" x2="14" y2="14" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
        </svg>
        <input ref={ref} type="search" role="searchbox" className="studio-search-input" {...rest} />
      </div>
    );
  }
);
