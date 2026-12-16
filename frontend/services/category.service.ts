import { ApiError, apiClient } from "@/lib/api/client";
import { getCategoryUrlSlug } from "@/lib/category-url";
import type { Category, CategoryCreateInput, CategoryDetails, CategoryNavigation, CategoryUpdateInput } from "@/types/category";
const ENDPOINT="/Categories";
export const categoryService={
 async getAll():Promise<Category[]>{return apiClient<Category[]>(ENDPOINT);},
 async getNavigation():Promise<CategoryNavigation[]>{return apiClient<CategoryNavigation[]>(`${ENDPOINT}/navigation`);},
 async getById(id:number):Promise<CategoryDetails>{return apiClient<CategoryDetails>(`${ENDPOINT}/${id}`);},
 async getBySlug(slug:string):Promise<CategoryDetails>{
  try {
   return await apiClient<CategoryDetails>(`${ENDPOINT}/slug/${encodeURIComponent(slug)}`);
  } catch (error) {
   if (!(error instanceof ApiError) || error.status !== 404) throw error;

   // New URLs use clean slugs. Older database rows may still have the category
   // display name stored in Slug, so map those records while they are repaired.
   const requestedSlug = getCategoryUrlSlug({name: slug, slug});
   const category = (await apiClient<Category[]>(ENDPOINT)).find(
    (item) => getCategoryUrlSlug(item) === requestedSlug,
   );

   if (!category) throw error;
   return apiClient<CategoryDetails>(`${ENDPOINT}/${category.id}`);
  }
 },
 async create(data:CategoryCreateInput):Promise<CategoryDetails>{return apiClient<CategoryDetails>(ENDPOINT,{method:"POST",body:JSON.stringify(data)});},
 async update(id:number,data:CategoryUpdateInput):Promise<CategoryDetails>{return apiClient<CategoryDetails>(`${ENDPOINT}/${id}`,{method:"PUT",body:JSON.stringify(data)});},
 async uploadImage(id:number,file:File):Promise<CategoryDetails>{const form=new FormData();form.append("file",file);return apiClient<CategoryDetails>(`${ENDPOINT}/${id}/image`,{method:"POST",body:form});},
 async removeImage(id:number):Promise<void>{await apiClient<void>(`${ENDPOINT}/${id}/image`,{method:"DELETE"});},
 async delete(id:number):Promise<void>{await apiClient<void>(`${ENDPOINT}/${id}`,{method:"DELETE"});}
};
