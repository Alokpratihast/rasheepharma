"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { ArrowLeft, CalendarDays, Loader2, Printer, ShoppingBag } from "lucide-react";
import { toast } from "sonner";

import { useAuth } from "@/components/providers/AuthProvider";
import { Button } from "@/components/ui/button";
import { customerEnquiryService } from "@/services/customer-enquiry.service";
import { enquiryService } from "@/services/enquiry.service";
import { quotationService } from "@/services/quotation.service";
import type { CustomerEnquiryListItem } from "@/types/customer-enquiry";
import type { EnquiryDetails } from "@/types/enquiry";
import type { QuotationDetails } from "@/types/quotation";

function formatDate(value: string) {
  return new Date(value).toLocaleDateString("en-IN", {
    day: "2-digit",
    month: "short",
    year: "numeric",
  });
}

function formatAmount(amount: number, currency: string) {
  try {
    return new Intl.NumberFormat("en-IN", { style: "currency", currency }).format(amount);
  } catch {
    return `${currency} ${amount.toLocaleString("en-IN")}`;
  }
}

export function EnquiryDetailsPage() {
  const params = useParams<{ id: string }>();
  const id = Number(params.id);
  const { token, isAuthenticated, isLoading: authLoading } = useAuth();
  const [summary, setSummary] = useState<CustomerEnquiryListItem | null>(null);
  const [enquiry, setEnquiry] = useState<EnquiryDetails | null>(null);
  const [quotation, setQuotation] = useState<QuotationDetails | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    if (authLoading) return;
    if (!isAuthenticated || !token || !Number.isInteger(id) || id <= 0) {
      return;
    }

    let active = true;
    async function load() {
      try {
        const [summaryResult, enquiryResult] = await Promise.all([
          customerEnquiryService.getMyEnquiry(id),
          enquiryService.getById(id, token!),
        ]);
        if (!active) return;
        setSummary(summaryResult);
        setEnquiry(enquiryResult);

        if (summaryResult.quotation) {
          const quote = await quotationService.getById(summaryResult.quotation.id, token!);
          if (active) setQuotation(quote);
        }
      } catch (error) {
        console.error("Failed to load enquiry details:", error);
        toast.error("Unable to load this enquiry. Please try again.");
      } finally {
        if (active) setLoading(false);
      }
    }

    void load();
    return () => { active = false; };
  }, [authLoading, id, isAuthenticated, token]);

  if (authLoading || (isAuthenticated && token && Number.isInteger(id) && id > 0 && loading)) {
    return <div className="flex min-h-[360px] items-center justify-center gap-2 text-sm text-gray-500"><Loader2 className="size-5 animate-spin" />Loading enquiry...</div>;
  }

  if (!isAuthenticated || !summary || !enquiry) {
    return <div className="rounded-2xl border bg-white p-8 text-center"><h1 className="text-xl font-semibold text-[#1B2A4A]">Enquiry not found</h1><p className="mt-2 text-sm text-gray-500">This enquiry may not exist or may not belong to your account.</p><Link href="/enquiries" className="mt-5 inline-flex h-9 items-center rounded-lg bg-primary px-4 text-sm font-medium text-primary-foreground">Back to My Enquiries</Link></div>;
  }

  return (
    <section className="space-y-6 print:space-y-0">
      <div className="flex flex-wrap items-center justify-between gap-3 print:hidden">
        <div>
          <Link href="/enquiries" className="inline-flex items-center gap-1 text-sm text-[#3E8F96]"><ArrowLeft className="size-4" /> My Enquiries</Link>
          <h1 className="mt-3 text-2xl font-bold text-[#1B2A4A]">{summary.enquiryNumber}</h1>
          <p className="mt-1 text-sm text-gray-500">Submitted {formatDate(summary.createdAt)}</p>
        </div>
        <span className="rounded-full bg-slate-100 px-3 py-1.5 text-xs font-semibold">{summary.enquiryStatus}</span>
      </div>

      <div className="rounded-2xl border border-[#e5e8e7] bg-white p-5 sm:p-6 print:hidden">
        <h2 className="text-lg font-semibold text-[#1B2A4A]">Enquiry Information</h2>
        <div className="mt-4 grid gap-4 sm:grid-cols-2">
          <div><p className="text-xs text-gray-500">Customer</p><p className="mt-1 text-sm">{enquiry.customerName}</p></div>
          <div><p className="text-xs text-gray-500">Email</p><p className="mt-1 text-sm">{enquiry.email}</p></div>
          <div><p className="text-xs text-gray-500">Business Type</p><p className="mt-1 text-sm">{enquiry.businessType || "—"}</p></div>
          <div><p className="text-xs text-gray-500">Delivery Location</p><p className="mt-1 text-sm">{[enquiry.shippingCity, enquiry.shippingState, enquiry.shippingPostalCode, enquiry.shippingCountry].filter(Boolean).join(", ") || "Not provided"}</p></div>
        </div>
        {enquiry.message && <div className="mt-4"><p className="text-xs text-gray-500">Message</p><p className="mt-1 whitespace-pre-wrap text-sm">{enquiry.message}</p></div>}
        <div className="mt-5 border-t pt-4">
          <h3 className="font-semibold text-[#1B2A4A]">Requested Products</h3>
          <div className="mt-3 space-y-3">
            {enquiry.items.map((item) => (
              <div key={item.id} className="flex flex-wrap justify-between gap-2 rounded-lg bg-gray-50 p-3">
                <div><p className="text-sm font-medium">{item.productName}</p><p className="text-xs text-gray-500">{[item.strength, item.packSize].filter(Boolean).join(" • ")}</p></div>
                <p className="text-sm font-semibold">Qty: {item.quantity.toLocaleString("en-IN")}</p>
              </div>
            ))}
          </div>
        </div>
      </div>

      <div className="rounded-2xl border border-[#e5e8e7] bg-white p-5 sm:p-6 print:border-0 print:p-0 print:shadow-none">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="text-lg font-semibold text-[#1B2A4A]">Quotation</h2>
          {quotation && <Button type="button" variant="outline" className="print:hidden" onClick={() => window.print()}><Printer className="mr-2 size-4" />Print / Save PDF</Button>}
        </div>
        {!quotation ? (
          <p className="mt-3 text-sm text-gray-500">A quotation has not been issued yet.</p>
        ) : (
          <div className="mt-4">
            <div className="grid gap-4 sm:grid-cols-3">
              <div><p className="text-xs text-gray-500">Quotation Number</p><p className="mt-1 font-semibold">{quotation.quoteNumber}</p></div>
              <div><p className="text-xs text-gray-500">Total Amount</p><p className="mt-1 font-semibold">{formatAmount(quotation.totalAmount, quotation.currency)}</p></div>
              <div><p className="text-xs text-gray-500">Valid Until</p><p className="mt-1 flex items-center gap-1 font-semibold"><CalendarDays className="size-4" />{formatDate(quotation.validUntil)}</p></div>
            </div>
            <p className="mt-3 text-xs text-gray-500">Status: {quotation.status}</p>
            <div className="mt-4 overflow-x-auto">
              <table className="w-full min-w-[520px] text-left text-sm">
                <thead className="border-b text-xs text-gray-500"><tr><th className="py-2">Product</th><th className="py-2">Quantity</th><th className="py-2">Unit Price</th><th className="py-2 text-right">Total</th></tr></thead>
                <tbody>{quotation.items.map((item) => <tr key={item.id} className="border-b last:border-0"><td className="py-3">{item.productName}<span className="block text-xs text-gray-500">{[item.strength, item.packSize].filter(Boolean).join(" • ")}</span></td><td className="py-3">{item.quantity}</td><td className="py-3">{formatAmount(item.unitPrice, quotation.currency)}</td><td className="py-3 text-right">{formatAmount(item.totalPrice, quotation.currency)}</td></tr>)}</tbody>
              </table>
            </div>
            {quotation.notes && <p className="mt-4 whitespace-pre-wrap text-sm text-gray-600">{quotation.notes}</p>}
          </div>
        )}
      </div>

      <div className="rounded-2xl border border-[#e5e8e7] bg-white p-5 sm:p-6 print:hidden">
        <h2 className="text-lg font-semibold text-[#1B2A4A]">Order & Payment</h2>
        {summary.order ? (
          <div className="mt-3 flex flex-wrap items-center justify-between gap-3">
            <div><p className="font-semibold">{summary.order.orderNumber}</p><p className="mt-1 text-sm text-gray-500">Order: {summary.order.orderStatus} · Payment: {summary.order.paymentStatus === "Completed" ? "Paid" : summary.order.paymentStatus}</p></div>
            <Link href={`/orders/${encodeURIComponent(summary.order.orderNumber)}`} className="inline-flex h-9 items-center rounded-lg bg-primary px-3 text-sm font-medium text-primary-foreground"><ShoppingBag className="mr-2 size-4" />View Order</Link>
          </div>
        ) : <p className="mt-3 text-sm text-gray-500">An order will appear here after final admin approval and order creation.</p>}
      </div>
    </section>
  );
}