export interface CustomerQuotationSummary {
  id: number;
  quoteNumber: string;
  totalAmount: number;
  currency: string;
  status: string;
  validUntil: string;
}

export interface CustomerOrderSummary {
  id: number;
  orderNumber: string;
  totalAmount: number;
  currency: string;
  orderStatus: string;
  paymentStatus: string;
}

export interface CustomerEnquiryListItem {
  id: number;
  enquiryNumber: string;
  enquiryStatus: string;
  createdAt: string;
  quotation: CustomerQuotationSummary | null;
  order: CustomerOrderSummary | null;
}

export interface CustomerEnquiryPage {
  items: CustomerEnquiryListItem[];
  page: number;
  pageSize: number;
  totalCount: number;
}