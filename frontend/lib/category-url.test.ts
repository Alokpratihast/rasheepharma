import { describe, expect, it } from "vitest";

import { getCategoryHref, getCategoryUrlSlug } from "@/lib/category-url";

describe("category URL helpers", () => {
  it("turns legacy display-name slugs into clean route slugs", () => {
    const category = {
      name: "Inhalers & Respules",
      slug: "Inhalers & Respules",
    };

    expect(getCategoryUrlSlug(category)).toBe("inhalers-and-respules");
    expect(getCategoryHref(category)).toBe(
      "/products/category/inhalers-and-respules",
    );
  });

  it("keeps an existing clean slug stable", () => {
    expect(
      getCategoryHref({
        name: "Inhalers & Respules",
        slug: "inhalers-and-respules",
      }),
    ).toBe("/products/category/inhalers-and-respules");
  });
});
