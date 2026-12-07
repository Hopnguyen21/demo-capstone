import type { PropsWithChildren } from "react";

const pageHeaderClassName =
  "portal-page-header flex flex-col justify-between gap-4 rounded-xl border px-5 py-4 shadow-sm sm:flex-row sm:items-start sm:px-6";

export const pageTitleClassName =
  "portal-page-title flex min-h-10 items-center gap-2.5 text-xl font-bold leading-tight tracking-tight text-slate-900 sm:text-2xl [&>svg]:shrink-0";

export function PageHeader({ children, className = "" }: PropsWithChildren<{ className?: string }>) {
  return <header className={`${pageHeaderClassName} ${className}`}>{children}</header>;
}
