import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { ProductTable } from "@/components/admin/products/ProductTable";
import type { ProductList } from "@/types/product";

const product: ProductList = {
  id: 3,
  name: "Test product",
  slug: "test-product",
  genericName: null,
  composition: null,
  uses: null,
  dosageForm: null,
  packSize: null,
  moq: null,
  manufacturer: null,
  brandName: null,
  categoryName: "Test category",
  startingPrice: null,
  primaryImageUrl: null,
  isActive: true,
  isFeatured: false,
};

describe("ProductTable Uses", () => {
  it("shows a compact full-value tooltip and handles missing Uses", () => {
    const withUses = renderToStaticMarkup(
      createElement(ProductTable, {
        products: [{ ...product, uses: "Supports product testing" }],
      }),
    );
    const withoutUses = renderToStaticMarkup(
      createElement(ProductTable, { products: [product] }),
    );

    expect(withUses).toContain('title="Supports product testing"');
    expect(withUses).toContain("truncate");
    expect(withoutUses).toContain("—");
  });
});
