"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import {
  CalendarDays,
  ChevronLeft,
  ChevronRight,
  ClipboardList,
  FileText,
  Loader2,
  ShoppingBag,
} from "lucide-react";
import { toast } from "sonner";

import { useAuth } from "@/components/providers/AuthProvider";
import { Button } from "@/components/ui/button";
import { customerEnquiryService } from "@/services/customer-enquiry.service";
import type {
  CustomerEnquiryListItem,
  CustomerEnquiryPage,
} from "@/types/customer-enquiry";

const PAGE_SIZE = 10;

function formatDate(value: string) {
  return new Date(value).toLocaleDateString("en-IN", {
    day: "2-digit",
    month: "short",
    year: "numeric",
  });
}

function formatAmount(amount: number, currency: string) {
  try {
    return new Intl.NumberFormat("en-IN", {
      style: "currency",
      currency,
      maximumFractionDigits: 2,
    }).format(amount);
  } catch {
    return `${currency} ${amount.toLocaleString("en-IN")}`;
  }
}

function statusClass(status: string) {
  switch (status.toLowerCase()) {
    case "approved":
    case "accepted":
    case "sent":
    case "completed":
      return "bg-green-50 text-green-700";
    case "rejected":
    case "failed":
    case "expired":
      return "bg-red-50 text-red-700";
    case "pending":
    case "draft":
    case "unpaid":
      return "bg-amber-50 text-amber-700";
    default:
      return "bg-slate-100 text-slate-700";
  }
}

function EnquiryCard({ enquiry }: { enquiry: CustomerEnquiryListItem }) {
  const paymentStatus =
    enquiry.order?.paymentStatus === "Completed"
      ? "Paid"
      : enquiry.order?.paymentStatus ?? "Unpaid";

  return (
    <article className="rounded-2xl border border-[#e5e8e7] bg-white p-5 shadow-sm sm:p-6">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
        <div>
          <p className="text-xs font-medium uppercase tracking-wide text-gray-400">
            Enquiry Number
          </p>
          <h2 className="mt-1 text-lg font-semibold text-[#1B2A4A]">
            {enquiry.enquiryNumber}
          </h2>
          <p className="mt-2 flex items-center gap-1.5 text-xs text-gray-500">
            <CalendarDays className="size-3.5" />
            Submitted {formatDate(enquiry.createdAt)}
          </p>
        </div>
        <span className={`inline-flex w-fit rounded-full px-3 py-1.5 text-xs font-semibold ${statusClass(enquiry.enquiryStatus)}`}>
          {enquiry.enquiryStatus}
        </span>
      </div>

      <div className="mt-5 grid gap-4 border-t border-gray-100 pt-5 sm:grid-cols-2 lg:grid-cols-4">
        <div>
          <p className="text-xs text-gray-500">Quotation</p>
          {enquiry.quotation ? (
            <>
              <p className="mt-1 text-sm font-semibold text-[#1B2A4A]">
                {enquiry.quotation.quoteNumber}
              </p>
              <span className={`mt-1 inline-flex rounded-full px-2 py-1 text-xs ${statusClass(enquiry.quotation.status)}`}>
                {enquiry.quotation.status}
              </span>
            </>
          ) : (
            <p className="mt-1 text-sm text-gray-400">Not generated</p>
          )}
        </div>
        <div>
          <p className="text-xs text-gray-500">Quotation Amount</p>
          <p className="mt-1 text-sm font-semibold text-[#1B2A4A]">
            {enquiry.quotation
              ? formatAmount(enquiry.quotation.totalAmount, enquiry.quotation.currency)
              : "—"}
          </p>
        </div>
        <div>
          <p className="text-xs text-gray-500">Valid Until</p>
          <p className="mt-1 text-sm font-semibold text-[#1B2A4A]">
            {enquiry.quotation ? formatDate(enquiry.quotation.validUntil) : "—"}
          </p>
        </div>
        <div>
          <p className="text-xs text-gray-500">Order / Payment</p>
          {enquiry.order ? (
            <>
              <p className="mt-1 text-sm font-semibold text-[#1B2A4A]">
                {enquiry.order.orderNumber}
              </p>
              <span className={`mt-1 inline-flex rounded-full px-2 py-1 text-xs ${statusClass(paymentStatus)}`}>
                {paymentStatus}
              </span>
            </>
          ) : (
            <p className="mt-1 text-sm text-gray-400">Order not created</p>
          )}
        </div>
      </div>

      <div className="mt-5 flex flex-wrap justify-end gap-2 border-t border-gray-100 pt-4">
        <Link href={`/enquiries/${enquiry.id}`} className="inline-flex h-9 items-center rounded-lg border border-[#3E8F96] px-3 text-sm font-medium text-[#3E8F96]">
          <FileText className="mr-2 size-4" />
          View Details
        </Link>
        {enquiry.order && (
          <Link href={`/orders/${encodeURIComponent(enquiry.order.orderNumber)}`} className="inline-flex h-9 items-center rounded-lg bg-[#3E8F96] px-3 text-sm font-medium text-white hover:bg-[#347b81]">
          <ShoppingBag className="mr-2 size-4" />
          View Order
        </Link>
        )}
      </div>
    </article>
  );
}

export function MyEnquiries() {
  const { isAuthenticated, isLoading: authLoading } = useAuth();
  const [data, setData] = useState<CustomerEnquiryPage | null>(null);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState(false);
  const [reloadVersion, setReloadVersion] = useState(0);

  useEffect(() => {
    const handleEnquiryCreated = () => {
      setLoading(true);
      setReloadVersion((current) => current + 1);
      toast.success("Your enquiries have been refreshed.");
    };
    window.addEventListener("enquiry:created", handleEnquiryCreated);
    return () => window.removeEventListener("enquiry:created", handleEnquiryCreated);
  }, []);

  useEffect(() => {
    if (authLoading || !isAuthenticated) return;

    let active = true;
    customerEnquiryService
      .getMyEnquiries(page, PAGE_SIZE)
      .then((result) => {
        if (!active) return;
        setLoadError(false);
        setData(result);
      })
      .catch((error) => {
        if (!active) return;
        console.error("Failed to load customer enquiries:", error);
        setLoadError(true);
        toast.error("Unable to load your enquiries. Please try again.");
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [authLoading, isAuthenticated, page, reloadVersion]);

  if (authLoading || (isAuthenticated && loading)) {
    return (
      <div className="flex min-h-[360px] items-center justify-center gap-2 text-sm text-gray-500">
        <Loader2 className="size-5 animate-spin" />
        Loading your enquiries...
      </div>
    );
  }

  if (!isAuthenticated) {
    return (
      <div className="mx-auto max-w-xl rounded-2xl border bg-white p-8 text-center">
        <ClipboardList className="mx-auto size-10 text-[#3E8F96]" />
        <h1 className="mt-4 text-xl font-semibold text-[#1B2A4A]">Sign in to view your enquiries</h1>
        <p className="mt-2 text-sm text-gray-500">Your enquiry history is available after signing in.</p>
        <Link href="/login" className="mt-5 inline-flex h-9 items-center rounded-lg bg-[#3E8F96] px-4 text-sm font-medium text-white">Sign In</Link>
      </div>
    );
  }

  if (loadError && !data) {
    return (
      <div className="rounded-2xl border border-[#e5e8e7] bg-white p-8 text-center">
        <h1 className="text-xl font-semibold text-[#1B2A4A]">Unable to load enquiries</h1>
        <p className="mt-2 text-sm text-gray-500">Check your connection and try again.</p>
        <Button
          type="button"
          className="mt-5"
          onClick={() => {
            setLoading(true);
            setReloadVersion((current) => current + 1);
          }}
        >
          Retry
        </Button>
      </div>
    );
  }

  const totalPages = Math.max(1, Math.ceil((data?.totalCount ?? 0) / PAGE_SIZE));

  return (
    <section>
      <div className="mb-7">
        <p className="text-sm font-medium text-[#3E8F96]">Customer Account</p>
        <h1 className="mt-1 text-2xl font-bold text-[#1B2A4A] sm:text-3xl">My Enquiries</h1>
        <p className="mt-2 text-sm text-gray-500">
          Track enquiry approvals, quotations, linked orders and payment status.
        </p>
      </div>

      {!data?.items.length ? (
        <div className="mx-auto max-w-xl rounded-2xl border border-[#e5e8e7] bg-white p-8 text-center">
          <ClipboardList className="mx-auto size-10 text-[#3E8F96]" />
          <h2 className="mt-4 text-xl font-semibold text-[#1B2A4A]">No enquiries yet</h2>
          <p className="mt-2 text-sm text-gray-500">Your submitted business enquiries will appear here.</p>
          <Link href="/products" className="mt-5 inline-flex h-9 items-center rounded-lg bg-[#3E8F96] px-4 text-sm font-medium text-white">Browse Products</Link>
        </div>
      ) : (
        <>
          <p className="mb-4 text-xs text-gray-500">
            Showing {(page - 1) * PAGE_SIZE + 1}–{Math.min(page * PAGE_SIZE, data.totalCount)} of {data.totalCount} enquiries
          </p>
          <div className="space-y-4">
            {data.items.map((enquiry) => (
              <EnquiryCard key={enquiry.id} enquiry={enquiry} />
            ))}
          </div>
          <div className="mt-6 flex items-center justify-between">
            <Button
              type="button"
              variant="outline"
              disabled={page <= 1}
              onClick={() => {
                setLoading(true);
                setPage((current) => Math.max(1, current - 1));
              }}
            >
              <ChevronLeft className="mr-1 size-4" /> Previous
            </Button>
            <span className="text-sm text-gray-500">Page {page} of {totalPages}</span>
            <Button
              type="button"
              variant="outline"
              disabled={page >= totalPages}
              onClick={() => {
                setLoading(true);
                setPage((current) => Math.min(totalPages, current + 1));
              }}
            >
              Next <ChevronRight className="ml-1 size-4" />
            </Button>
          </div>
        </>
      )}
    </section>
  );
}