import { apiClient } from "@/lib/api/client";
import type {
  CustomerEnquiryListItem,
  CustomerEnquiryPage,
} from "@/types/customer-enquiry";

const ENDPOINT = "/customer/enquiries";

export const customerEnquiryService = {
  async getMyEnquiries(page = 1, pageSize = 10): Promise<CustomerEnquiryPage> {
    return apiClient<CustomerEnquiryPage>(
      `${ENDPOINT}?page=${page}&pageSize=${pageSize}`,
      { method: "GET" },
    );
  },

  async getMyEnquiry(id: number): Promise<CustomerEnquiryListItem> {
    return apiClient<CustomerEnquiryListItem>(
      `${ENDPOINT}/${id}`,
      { method: "GET" },
    );
  },
};