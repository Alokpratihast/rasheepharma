import type { ProductCreateInput } from "@/types/product";
import { slugify } from "@/lib/slugify";

export interface ProductFormValues {
  name: string;
  slug: string;
  genericName: string;
  composition: string;
  dosageForm: string;
  description: string;
  uses: string;
  brandName: string;
  manufacturer: string;
  categoryId: string;
  isActive: boolean;
  isFeatured: boolean;
}

export function buildProductPayload(values: ProductFormValues): ProductCreateInput {
  return {
    name: values.name.trim(),
    slug: slugify(values.slug),
    genericName: values.genericName.trim() || null,
    composition: values.composition.trim() || null,
    dosageForm: values.dosageForm.trim() || null,
    description: values.description.trim() || null,
    uses: values.uses.trim() || null,
    brandName: values.brandName.trim() || null,
    manufacturer: values.manufacturer.trim() || null,
    categoryId: Number(values.categoryId),
    isActive: values.isActive,
    isFeatured: values.isFeatured,
  };
}
