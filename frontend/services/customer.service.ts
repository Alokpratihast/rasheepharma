import {apiClient} from "@/lib/api/client";
import type {CustomerDetails,CustomerListResponse} from "@/types/customer";
export const customerService={
 getCustomers(search:string,page:number,pageSize=20):Promise<CustomerListResponse>{const params=new URLSearchParams({page:String(page),pageSize:String(pageSize)});if(search.trim())params.set("search",search.trim());return apiClient<CustomerListResponse>(`/Admin/customers?${params.toString()}`);},
 getCustomerDetails(id:number):Promise<CustomerDetails>{return apiClient<CustomerDetails>(`/Admin/customers/${id}`);}
};