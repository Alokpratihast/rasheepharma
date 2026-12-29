
"use client";

import { Suspense, useEffect, useState } from "react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { CheckCircle2, Loader2, XCircle } from "lucide-react";
import { paymentService } from "@/services/paymentService";

type ConfirmationState = "loading" | "success" | "legacy" | "error";

function PaymentSuccessContent() {
  const searchParams = useSearchParams();
  const paypalOrderId = searchParams.get("token");
  const stripeSessionId = searchParams.get("session_id");

  const [state, setState] = useState<ConfirmationState>(() => {
    if (paypalOrderId) return "loading";
    if (stripeSessionId) return "legacy";
    return "error";
  });

  const [orderNumber, setOrderNumber] = useState("");

  const [errorMessage, setErrorMessage] = useState(() =>
    !paypalOrderId && !stripeSessionId
      ? "No PayPal payment reference was received."
      : ""
  );

  useEffect(() => {
    if (!paypalOrderId) return;

    let active = true;

    void paymentService
      .capturePayPalOrder(paypalOrderId)
      .then((result) => {
        if (!active) return;

        setOrderNumber(result.orderNumber);
        setState("success");
      })
      .catch((error: unknown) => {
        if (!active) return;

        setErrorMessage(
          error instanceof Error
            ? error.message
            : "We could not confirm the PayPal payment. Check your orders and contact support if needed."
        );

        setState("error");
      });

    return () => {
      active = false;
    };
  }, [paypalOrderId]);

  const title =
    state === "success"
      ? "Payment Successful"
      : state === "loading"
        ? "Confirming Payment"
        : state === "legacy"
          ? "Payment Submitted"
          : "Payment Confirmation Needed";

  return (
    <main className="flex min-h-screen items-center justify-center bg-background px-6 py-12">
      <div className="w-full max-w-md rounded-2xl border bg-card p-8 text-center shadow-sm sm:p-10">
        {state === "loading" ? (
          <Loader2 className="mx-auto size-12 animate-spin text-primary" />
        ) : state === "success" ? (
          <CheckCircle2 className="mx-auto size-14 text-green-600" />
        ) : state === "error" ? (
          <XCircle className="mx-auto size-14 text-red-500" />
        ) : (
          <CheckCircle2 className="mx-auto size-14 text-primary" />
        )}

        <h1 className="mt-6 text-3xl font-bold tracking-tight">
          {title}
        </h1>

        <p className="mt-3 text-muted-foreground">
          {state === "loading"
            ? "PayPal approved the payment. We are confirming it with PayPal now."
            : state === "success"
              ? "Your payment is confirmed and the order has been marked as paid."
              : state === "legacy"
                ? "Your earlier Stripe payment is being confirmed. Check your order status shortly."
                : errorMessage}
        </p>

        {orderNumber && (
          <p className="mt-4 rounded-lg bg-muted/50 px-4 py-3 text-sm font-medium">
            Order {orderNumber}
          </p>
        )}

        <div className="mt-7 flex flex-col gap-3 sm:flex-row sm:justify-center">
          {orderNumber ? (
            <Link
              href={`/orders/${encodeURIComponent(orderNumber)}`}
              className="rounded-xl bg-primary px-5 py-3 text-sm font-semibold text-primary-foreground"
            >
              View Order
            </Link>
          ) : null}

          <Link
            href="/orders"
            className="rounded-xl border px-5 py-3 text-sm font-semibold"
          >
            View My Orders
          </Link>
        </div>
      </div>
    </main>
  );
}

export default function PaymentSuccessPage() {
  return (
    <Suspense
      fallback={
        <main className="flex min-h-screen items-center justify-center px-6">
          <Loader2 className="size-6 animate-spin" />
        </main>
      }
    >
      <PaymentSuccessContent />
    </Suspense>
  );
}
