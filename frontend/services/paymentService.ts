import { apiClient } from "@/lib/api/client";

import type {
  PayPalCaptureResponse,
  PayPalCheckoutResponse,
} from "@/types/payment";

const PAYMENT_ENDPOINT = "/Payments";

export const paymentService = {
  async createPayPalOrder(orderId: number): Promise<PayPalCheckoutResponse> {
    return apiClient<PayPalCheckoutResponse>(
      `${PAYMENT_ENDPOINT}/paypal/create-order`,
      {
        method: "POST",
        body: JSON.stringify({ orderId }),
      }
    );
  },

  async capturePayPalOrder(payPalOrderId: string): Promise<PayPalCaptureResponse> {
    return apiClient<PayPalCaptureResponse>(
      `${PAYMENT_ENDPOINT}/paypal/capture`,
      {
        method: "POST",
        body: JSON.stringify({ payPalOrderId }),
      }
    );
  },
};
