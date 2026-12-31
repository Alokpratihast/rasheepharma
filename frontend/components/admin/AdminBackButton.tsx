"use client";

import { useRouter } from "next/navigation";
import { ArrowLeft } from "lucide-react";

export function AdminBackButton() {
  const router = useRouter();

  const handleBack = () => {
    const referrer = document.referrer;

    if (referrer) {
      try {
        const previousUrl = new URL(referrer);
        if (
          previousUrl.origin === window.location.origin &&
          previousUrl.pathname.startsWith("/admin")
        ) {
          router.back();
          return;
        }
      } catch {
        // Fall back to the admin dashboard when the referrer is invalid.
      }
    }

    router.push("/admin/dashboard");
  };

  return (
    <div className="px-4 pt-4 sm:px-6 lg:px-8">
      <button
        type="button"
        onClick={handleBack}
        className="inline-flex min-h-9 items-center gap-2 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm font-medium text-slate-700 shadow-sm transition hover:border-emerald-300 hover:bg-emerald-50 hover:text-[#087f68] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-emerald-700"
        aria-label="Go back to the previous admin page"
      >
        <ArrowLeft aria-hidden="true" className="size-4" />
        Back
      </button>
    </div>
  );
}
