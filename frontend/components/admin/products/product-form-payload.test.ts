import { describe, expect, it } from "vitest";
import { buildProductPayload, type ProductFormValues } from "@/components/admin/products/product-form-payload";

const formValues: ProductFormValues = {
  name: " Test product ",
  slug: " Test Product ",
  genericName: "",
  composition: "",
  dosageForm: "",
  description: "",
  uses: "  For testing and validation  ",
  brandName: "",
  manufacturer: "",
  categoryId: "4",
  isActive: true,
  isFeatured: false,
};

describe("buildProductPayload Uses", () => {
  it("includes the trimmed Uses value in the create/update payload", () => {
    expect(buildProductPayload(formValues)).toMatchObject({
      uses: "For testing and validation",
      categoryId: 4,
    });
  });

  it("sends null when Uses is cleared", () => {
    expect(buildProductPayload({ ...formValues, uses: "  " }).uses).toBeNull();
  });
});
