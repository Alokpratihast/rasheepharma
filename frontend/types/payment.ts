export interface PayPalCheckoutResponse {
  checkoutUrl: string | null;
  isPaid: boolean;
  orderNumber: string;
}

export interface PayPalCaptureResponse {
  orderNumber: string;
  status: string;
}
