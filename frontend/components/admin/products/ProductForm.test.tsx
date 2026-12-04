import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { ProductForm } from "@/components/admin/products/ProductForm";
import type { ProductDetails } from "@/types/product";

describe("ProductForm Uses", () => {
  it("renders an optional Uses textarea prefilled when editing", () => {
    const product: ProductDetails = {
      id: 1,
      name: "Test product",
      slug: "test-product",
      genericName: null,
      composition: null,
      dosageForm: null,
      description: null,
      uses: "Saved product uses",
      brandName: null,
      manufacturer: null,
      categoryId: 4,
      categoryName: "Test category",
      isActive: true,
      isFeatured: false,
      variants: [],
      images: [],
    };

    const markup = renderToStaticMarkup(createElement(ProductForm, { product }));

    expect(markup).toContain('for="uses"');
    expect(markup).toContain('id="uses"');
    expect(markup).toContain('placeholder="Enter product uses..."');
    expect(markup).toContain("Saved product uses");
  });
});
