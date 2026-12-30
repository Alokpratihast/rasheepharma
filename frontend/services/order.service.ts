import { apiClient } from "@/lib/api/client";

import type {
  CreateOrderRequest,
  Order,
} from "@/types/order";

const ORDER_ENDPOINT = "/Orders";

export const orderService = {
  async createOrder(
    data: CreateOrderRequest,
    idempotencyKey: string,
  ): Promise<Order> {
    return apiClient<Order>(ORDER_ENDPOINT, {
      method: "POST",
      headers: {
        "Idempotency-Key": idempotencyKey,
      },
      body: JSON.stringify(data),
    });
  },

  async approveEnquiry(enquiryId: number): Promise<Order> {
    return apiClient<Order>(`${ORDER_ENDPOINT}/admin/enquiries/${enquiryId}/approve`, {
      method: "POST",
    });
  },

  async getMyOrders(): Promise<Order[]> {
    return apiClient<Order[]>(`${ORDER_ENDPOINT}/my-orders`, {
      method: "GET",
    });
  },

  async getAllOrders(): Promise<Order[]> {
    return apiClient<Order[]>(`${ORDER_ENDPOINT}/admin`, {
      method: "GET",
    });
  },

  async getAdminOrderById(id: number): Promise<Order> {
    return apiClient<Order>(`${ORDER_ENDPOINT}/admin/${id}`, {
      method: "GET",
    });
  },

  async getOrderById(id: number): Promise<Order> {
    return apiClient<Order>(`${ORDER_ENDPOINT}/${id}`, {
      method: "GET",
    });
  },

  async getOrderByNumber(orderNumber: string): Promise<Order> {
    return apiClient<Order>(
      `${ORDER_ENDPOINT}/number/${encodeURIComponent(orderNumber)}`,
      {
        method: "GET",
      }
    );
  },

  async updateStatus(
    id: number,
    data: {
      status: string;
      comment?: string;
    }
  ): Promise<void> {
    await apiClient<void>(`${ORDER_ENDPOINT}/${id}/status`, {
      method: "PATCH",
      body: JSON.stringify(data),
    });
  },
};
