import { slugify } from "@/lib/slugify";

export interface CategoryUrlInput {
  name: string;
  slug?: string | null;
}

export function getCategoryUrlSlug(category: CategoryUrlInput): string {
  return slugify(category.slug?.trim() || category.name);
}

export function getCategoryHref(category: CategoryUrlInput): string {
  return `/products/category/${encodeURIComponent(getCategoryUrlSlug(category))}`;
}
