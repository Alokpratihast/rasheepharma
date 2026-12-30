"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { AlertCircle, Loader2, ShoppingBag } from "lucide-react";
import { useRouter } from "next/navigation";
import { toast } from "sonner";

import { Button } from "@/components/ui/button";
import { useAuth } from "@/components/providers/AuthProvider";

import { cartService } from "@/services/cart.service";
import { orderService } from "@/services/order.service";
import { paymentService } from "@/services/paymentService";

import { CheckoutAddress } from "./CheckoutAddress";
import { CheckoutSummary } from "./CheckoutSummary";

import type { Cart } from "@/types/cart";

const MINIMUM_DIRECT_ORDER_VALUE = 200;

export function Checkout() {
  const router = useRouter();
  const { isAuthenticated, isLoading: authLoading } = useAuth();

  const [cart, setCart] = useState<Cart | null>(null);
  const [selectedAddressId, setSelectedAddressId] =
    useState<number | null>(null);
  const [isLoadingCart, setIsLoadingCart] = useState(true);
  const [isPlacingOrder, setIsPlacingOrder] = useState(false);

  // Reuse the same key if the customer retries the same address/cart attempt.
  // This prevents duplicate direct orders after a network or PayPal checkout error.
  const idempotencyAttempt = useRef<{
    addressId: number;
    key: string;
  } | null>(null);

  const handleAddressSelect = useCallback((addressId: number) => {
    setSelectedAddressId(addressId);
  }, []);

  useEffect(() => {
    if (authLoading) return;

    if (!isAuthenticated) {
      router.push(`/login?redirect=${encodeURIComponent("/checkout")}`);
      return;
    }

    const loadCart = async () => {
      try {
        setIsLoadingCart(true);
        const data = await cartService.getCart();
        setCart(data);
      } catch (error) {
        console.error("Failed to load cart:", error);
        toast.error("Unable to load your cart. Please try again.");
      } finally {
        setIsLoadingCart(false);
      }
    };

    void loadCart();
  }, [authLoading, isAuthenticated, router]);

  const handlePlaceOrder = async () => {
    if (!selectedAddressId) {
      toast.error("Please select a delivery address.");
      return;
    }

    if (!cart || cart.items.length === 0) {
      toast.error("Your cart is empty.");
      return;
    }

    if (cart.totalAmount < MINIMUM_DIRECT_ORDER_VALUE) {
      toast.error("Direct purchase requires a minimum order value of $200 USD.");
      return;
    }

    try {
      setIsPlacingOrder(true);

      if (
        !idempotencyAttempt.current ||
        idempotencyAttempt.current.addressId !== selectedAddressId
      ) {
        idempotencyAttempt.current = {
          addressId: selectedAddressId,
          key: crypto.randomUUID(),
        };
      }

      const order = await orderService.createOrder(
        { addressId: selectedAddressId },
        idempotencyAttempt.current.key,
      );

      const checkout = await paymentService.createPayPalOrder(order.id);

      if (checkout.isPaid) {
        router.push(`/orders/${encodeURIComponent(checkout.orderNumber || order.orderNumber)}`);
        return;
      }

      if (!checkout.checkoutUrl) {
        throw new Error("PayPal did not return a checkout link. Your order remains pending; please retry.");
      }

      const approvalUrl = new URL(checkout.checkoutUrl);
      const isPayPalHost =
        approvalUrl.hostname === "paypal.com" ||
        approvalUrl.hostname.endsWith(".paypal.com");

      if (approvalUrl.protocol !== "https:" || !isPayPalHost) {
        throw new Error("PayPal returned an invalid checkout link. Please contact support.");
      }

      window.location.assign(approvalUrl.toString());
    } catch (error) {
      console.error("Failed to start direct purchase checkout:", error);
      toast.error(
        error instanceof Error
          ? error.message
          : "Unable to start checkout. Please try again.",
      );
    } finally {
      setIsPlacingOrder(false);
    }
  };

  if (authLoading) {
    return (
      <div className="flex min-h-[400px] items-center justify-center">
        <div className="flex items-center gap-2 text-sm text-[#666]">
          <Loader2 className="size-5 animate-spin" />
          Checking your account...
        </div>
      </div>
    );
  }

  if (isLoadingCart) {
    return (
      <div className="flex min-h-[400px] items-center justify-center">
        <div className="flex items-center gap-2 text-sm text-[#666]">
          <Loader2 className="size-5 animate-spin" />
          Loading checkout...
        </div>
      </div>
    );
  }

  if (!cart || cart.items.length === 0) {
    return (
      <div className="mx-auto max-w-xl rounded-2xl border border-[#e5e8e7] bg-white p-8 text-center sm:p-10">
        <div className="mx-auto flex size-14 items-center justify-center rounded-full bg-[#E8F4F4]">
          <ShoppingBag className="size-7 text-[#3E8F96]" />
        </div>

        <h1 className="mt-5 text-2xl font-bold text-[#1B2A4A]">
          Your cart is empty
        </h1>

        <p className="mt-2 text-sm leading-6 text-[#777]">
          Add some products to your cart before proceeding to checkout.
        </p>

        <Button
          type="button"
          onClick={() => router.push("/products")}
          className="mt-6 bg-[#3E8F96] text-white hover:bg-[#347b81]"
        >
          Continue Shopping
        </Button>
      </div>
    );
  }

  return (
    <div>
      <div className="mb-8">
        <h1 className="text-2xl font-bold text-[#1B2A4A] sm:text-3xl">
          Checkout
        </h1>
        <p className="mt-2 text-sm text-[#777] sm:text-base">
          Confirm your delivery address and review your direct purchase.
        </p>
      </div>

      <div className="grid gap-6 lg:grid-cols-[1fr_420px]">
        <div className="space-y-6">
          <CheckoutAddress
            selectedAddressId={selectedAddressId}
            onAddressSelect={handleAddressSelect}
          />

          <div className="flex gap-3 rounded-xl border border-[#e5e8e7] bg-[#FAFAFA] p-4">
            <AlertCircle className="mt-0.5 size-5 shrink-0 text-[#3E8F96]" />
            <div>
              <p className="text-sm font-semibold text-[#1B2A4A]">
                Direct purchase
              </p>
              <p className="mt-1 text-xs leading-5 text-[#777]">
                Your order will be created as payment pending. You will be redirected to PayPal to complete payment. No enquiry or quotation approval is required.
              </p>
            </div>
          </div>
        </div>

        <div className="lg:sticky lg:top-24 lg:self-start">
          <CheckoutSummary
            cart={cart}
            onPlaceOrder={handlePlaceOrder}
            isPlacingOrder={isPlacingOrder}
            disabled={!selectedAddressId}
          />
        </div>
      </div>
    </div>
  );
}
