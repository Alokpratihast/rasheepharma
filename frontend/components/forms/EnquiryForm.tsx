"use client";

import { FormEvent, useCallback, useEffect, useMemo, useState } from "react";
import { CheckCircle2, Plus, Send, Trash2 } from "lucide-react";
import { useRouter } from "next/navigation";
import { toast } from "sonner";
import type { Country } from "react-phone-number-input";

import { Button } from "@/components/ui/button";
import { PhoneCountryFields } from "@/components/forms/PhoneCountryFields";
import { CheckoutAddress } from "@/components/checkout/CheckoutAddress";
import { productService } from "@/services/product.service";
import { enquiryService } from "@/services/enquiry.service";
import { useAuth } from "@/components/providers/AuthProvider";

import type { ProductList, ProductVariant } from "@/types/product";

interface EnquiryFormProps {
  productName?: string;
  productVariantId?: number;
  onSuccess?: () => void;
  initialMessage?: string;
  initialCountry?: Country;
  initialProductId?: number;
}

const PENDING_ENQUIRY_KEY = "pending_enquiry";

interface EnquiryRow {
  id: number;
  productId: string;
  variantId: string;
  quantity: string;
  message: string;
  variants: ProductVariant[];
  variantsLoading: boolean;
}

interface PendingEnquiry {
  customerName: string;
  email: string;
  phoneNumber?: string;
  country: Country;
  businessType: string;
  message: string;
  items?: Array<{
    productId: string;
    variantId: string;
    quantity: string;
    message?: string;
  }>;
  // Legacy scalar fields are read to preserve pending enquiries created by older builds.
  quantity?: string;
  selectedProductId?: string;
  selectedVariantId?: string;
}

function createEmptyRow(id: number): EnquiryRow {
  return {
    id,
    productId: "",
    variantId: "",
    quantity: "1",
    message: "",
    variants: [],
    variantsLoading: false,
  };
}

function readPendingEnquiry(): PendingEnquiry | null {
  if (typeof window === "undefined") return null;
  const stored = window.sessionStorage.getItem(PENDING_ENQUIRY_KEY);
  if (!stored) return null;

  try {
    return JSON.parse(stored) as PendingEnquiry;
  } catch (error) {
    console.error("Failed to parse pending enquiry:", error);
    return null;
  }
}

export function EnquiryForm(props: EnquiryFormProps) {
  const { token, isAuthenticated, isLoading: authLoading } = useAuth();
  const initialPending = useMemo(
    () => (!authLoading && isAuthenticated ? readPendingEnquiry() : null),
    [authLoading, isAuthenticated],
  );

  useEffect(() => {
    if (!authLoading && isAuthenticated && initialPending) {
      window.sessionStorage.removeItem(PENDING_ENQUIRY_KEY);
    }
  }, [authLoading, isAuthenticated, initialPending]);

  if (authLoading) return null;

  return (
    <EnquiryFormContent
      key={isAuthenticated ? "authenticated" : "guest"}
      {...props}
      token={token}
      isAuthenticated={isAuthenticated}
      initialPending={initialPending}
    />
  );
}

interface EnquiryFormContentProps extends EnquiryFormProps {
  token: string | null;
  isAuthenticated: boolean;
  initialPending: PendingEnquiry | null;
}

function EnquiryFormContent({
  productName,
  productVariantId,
  onSuccess,
  initialMessage,
  initialCountry,
  initialProductId,
  token,
  isAuthenticated,
  initialPending,
}: EnquiryFormContentProps) {
  const router = useRouter();

  const [customerName, setCustomerName] = useState(initialPending?.customerName ?? "");
  const [email, setEmail] = useState(initialPending?.email ?? "");
  const [phoneNumber, setPhoneNumber] = useState<string | undefined>(initialPending?.phoneNumber);
  const [country, setCountry] = useState<Country>(
    initialPending?.country ?? initialCountry ?? "IN",
  );
  const [businessType, setBusinessType] = useState(initialPending?.businessType ?? "");
  const [message, setMessage] = useState(initialPending?.message ?? initialMessage ?? "");

  const initialRows = useMemo(() => {
    const pendingItems = initialPending?.items;
    if (pendingItems?.length) {
      return pendingItems.map((item, index) => ({
        ...createEmptyRow(index + 1),
        productId: item.productId,
        variantId: item.variantId,
        quantity: item.quantity || "1",
        message: item.message ?? "",
        variantsLoading: Boolean(item.productId),
      }));
    }

    if (initialPending?.selectedProductId || initialPending?.selectedVariantId) {
      const productId = initialPending.selectedProductId ?? "";
      return [{
        ...createEmptyRow(1),
        productId,
        variantId: initialPending.selectedVariantId ?? "",
        quantity: initialPending.quantity ?? "1",
        variantsLoading: Boolean(productId),
      }];
    }

    const productId = initialProductId ? String(initialProductId) : "";
    return [{
      ...createEmptyRow(1),
      productId,
      variantId: productVariantId ? String(productVariantId) : "",
      variantsLoading: Boolean(productId),
    }];
  }, [initialPending, initialProductId, productVariantId]);

  const [rows, setRows] = useState<EnquiryRow[]>(initialRows);
  const [nextRowId, setNextRowId] = useState(
    Math.max(0, ...initialRows.map((row) => row.id)) + 1,
  );
  const [products, setProducts] = useState<ProductList[]>([]);
  const [productsLoaded, setProductsLoaded] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const [success, setSuccess] = useState("");
  const [addressId, setAddressId] = useState<number | null>(null);
  const handleAddressSelect = useCallback((selectedId: number) => {
    setAddressId(selectedId);
    setError("");
  }, []);

  const loadingProducts = !productsLoaded;
  const isProductEnquiry = Boolean(productVariantId || initialProductId);

  useEffect(() => {
    let isActive = true;

    const loadProducts = async () => {
      try {
        const data = await productService.getAll();
        if (!isActive) return;
        setProducts(data.filter((product) => product.isActive));
      } catch (loadError) {
        if (!isActive) return;
        console.error("Failed to load products:", loadError);
        setError("Unable to load products. Please try again.");
      } finally {
        if (isActive) setProductsLoaded(true);
      }
    };

    void loadProducts();
    return () => {
      isActive = false;
    };
  }, []);

  const selectedProductIdsKey = rows
    .map((row) => `${row.id}:${row.productId}`)
    .join("|");

  useEffect(() => {
    if (!selectedProductIdsKey) return;

    let isActive = true;
    const productIds = [...new Set(
      selectedProductIdsKey
        .split("|")
        .map((entry) => entry.slice(entry.indexOf(":") + 1))
        .filter(Boolean),
    )];

    const loadVariants = async () => {
      const variantResults = await Promise.all(
        productIds.map(async (productId) => {
          try {
            const product = await productService.getById(Number(productId));
            return {
              productId,
              variants: product.variants.filter((variant) => variant.isActive),
            };
          } catch (loadError) {
            console.error("Failed to load product variants:", loadError);
            return { productId, variants: [] as ProductVariant[] };
          }
        }),
      );

      if (!isActive) return;
      const variantsByProduct = new Map(
        variantResults.map((result) => [result.productId, result.variants]),
      );

      setRows((current) =>
        current.map((row) => {
          const variants = variantsByProduct.get(row.productId);
          if (!variants) return row;
          const variantStillExists = variants.some(
            (variant) => String(variant.id) === row.variantId,
          );
          return {
            ...row,
            variants,
            variantsLoading: false,
            variantId: variantStillExists ? row.variantId : "",
          };
        }),
      );
    };

    void loadVariants();
    return () => {
      isActive = false;
    };
  }, [selectedProductIdsKey]);

  function updateRow(rowId: number, changes: Partial<EnquiryRow>) {
    setRows((current) =>
      current.map((row) => row.id === rowId ? { ...row, ...changes } : row),
    );
    setError("");
  }

  function addRow() {
    if (rows.length >= 20) {
      setError("An enquiry can contain a maximum of 20 product variants.");
      return;
    }
    setRows((current) => [...current, createEmptyRow(nextRowId)]);
    setNextRowId((current) => current + 1);
    setError("");
  }

  function removeRow(rowId: number) {
    setRows((current) => current.length > 1
      ? current.filter((row) => row.id !== rowId)
      : [createEmptyRow(rowId)]);
    setError("");
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    setSuccess("");

    const completedRows = rows.filter((row) => row.productId || row.variantId);
    if (completedRows.length === 0) {
      setError("Please add at least one product to your enquiry.");
      return;
    }

    const invalidRow = completedRows.find(
      (row) => !row.productId || !row.variantId || row.variantsLoading ||
        !row.variants.some((variant) => String(variant.id) === row.variantId),
    );

    if (invalidRow) {
      setError("Please select a valid product and strength / pack for every product row.");
      return;
    }

    const duplicateVariant = completedRows.some((row, index) =>
      completedRows.findIndex((candidate) => candidate.variantId === row.variantId) !== index,
    );
    if (duplicateVariant) {
      setError("The same product variant can only be added once. Select a different variant or remove the duplicate row.");
      return;
    }

    const items = completedRows.map((row) => ({
      productVariantId: Number(row.variantId),
      quantity: Number(row.quantity),
      message: row.message.trim() || null,
    }));

    if (items.some((item) => !Number.isInteger(item.quantity) || item.quantity <= 0)) {
      setError("Please enter a valid positive whole-number quantity for every selected product.");
      return;
    }

    if (!isAuthenticated || !token) {
      const pendingEnquiry: PendingEnquiry = {
        customerName,
        email,
        phoneNumber,
        country,
        businessType,
        message,
        items: rows.map((row) => ({
          productId: row.productId,
          variantId: row.variantId,
          quantity: row.quantity,
          message: row.message,
        })),
      };

      sessionStorage.setItem(PENDING_ENQUIRY_KEY, JSON.stringify(pendingEnquiry));
      router.push("/login?redirect=enquiry");
      return;
    }

    if (!addressId) {
      setError("Please select or add a delivery address before submitting your enquiry.");
      return;
    }

    try {
      setSubmitting(true);
      const enquiry = await enquiryService.create(
        {
          addressId,
          customerName: customerName.trim(),
          email: email.trim(),
          phoneNumber: phoneNumber || null,
          country,
          businessType: businessType || null,
          message: message.trim() || null,
          items,
        },
        token,
      );

      const successMessage = enquiry.enquiryNumber
        ? `Enquiry ${enquiry.enquiryNumber} submitted successfully.`
        : "Your enquiry has been submitted successfully. Our team will get back to you soon.";
      setSuccess(successMessage);
      toast.success("Enquiry submitted", { description: successMessage });
      window.dispatchEvent(new Event("enquiry:created"));
      setCustomerName("");
      setEmail("");
      setPhoneNumber(undefined);
      setBusinessType("");
      setMessage("");
      setRows([createEmptyRow(1)]);
      setNextRowId(2);
      onSuccess?.();
    } catch (submitError) {
      console.error("Failed to submit enquiry:", submitError);
      if (
        submitError &&
        typeof submitError === "object" &&
        "message" in submitError &&
        typeof submitError.message === "string"
      ) {
        setError(submitError.message);
      } else {
        setError("Unable to submit your enquiry. Please try again.");
      }
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <form
      onSubmit={handleSubmit}
      className="rounded-2xl border border-[#e5e8e7] bg-white p-6 shadow-sm sm:p-8"
    >
      <div className="mb-6">
        <p className="text-xs font-semibold uppercase tracking-[0.16em] text-[#F5821F]">
          Business Enquiry
        </p>
        <h2 className="mt-2 text-2xl font-semibold tracking-tight text-[#1B2A4A]">
          {isProductEnquiry ? `Enquire about ${productName ?? "this product"}` : "Send us your enquiry"}
        </h2>
        <p className="mt-2 text-sm leading-6 text-[#595959]">
          Share your requirements and our team will get back to you.
        </p>
      </div>

      <div className="grid gap-5 sm:grid-cols-2">
        <div>
          <label htmlFor="customer-name" className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
            Customer Name <span className="text-[#F5821F]">*</span>
          </label>
          <input
            id="customer-name"
            name="customerName"
            type="text"
            required
            autoComplete="name"
            value={customerName}
            onChange={(event) => setCustomerName(event.target.value)}
            placeholder="Enter your name"
            className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none transition-colors placeholder:text-[#999] focus:border-[#3E8F96]"
          />
        </div>
        <div>
          <label htmlFor="email" className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
            Email <span className="text-[#F5821F]">*</span>
          </label>
          <input
            id="email"
            name="email"
            type="email"
            required
            autoComplete="email"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            placeholder="you@company.com"
            className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none transition-colors placeholder:text-[#999] focus:border-[#3E8F96]"
          />
        </div>
      </div>

      <div className="mt-5">
        <PhoneCountryFields
          country={country}
          phoneNumber={phoneNumber}
          onCountryChange={setCountry}
          onPhoneChange={setPhoneNumber}
        />
      </div>

      <div className="mt-5">
        <label htmlFor="business-type" className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
          Business Type
        </label>
        <select
          id="business-type"
          name="businessType"
          value={businessType}
          onChange={(event) => setBusinessType(event.target.value)}
          className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none focus:border-[#3E8F96]"
        >
          <option value="">Select business type</option>
          <option value="Distributor">Distributor</option>
          <option value="Wholesaler">Wholesaler</option>
          <option value="Retailer">Retailer</option>
          <option value="Exporter">Exporter</option>
          <option value="Hospital">Hospital</option>
          <option value="Pharmacy">Pharmacy</option>
          <option value="Other">Other</option>
        </select>
      </div>

      {isAuthenticated && (
        <div className="mt-6">
          <CheckoutAddress
            selectedAddressId={addressId}
            onAddressSelect={handleAddressSelect}
          />
        </div>
      )}

      <div className="mt-7">
        <div className="mb-3 flex flex-col justify-between gap-2 sm:flex-row sm:items-center">
          <div>
            <h3 className="text-sm font-semibold text-[#1B2A4A]">Products Required</h3>
            <p className="mt-1 text-xs text-[#777]">
              Add multiple products or different variants of the same product.
            </p>
          </div>
          <Button type="button" variant="outline" onClick={addRow} className="gap-2">
            <Plus className="size-4" /> Add Product
          </Button>
        </div>

        <div className="space-y-4">
          {rows.map((row, index) => (
            <div key={row.id} className="rounded-xl border border-[#e5e8e7] p-4">
              <div className="mb-3 flex items-center justify-between">
                <p className="text-xs font-semibold uppercase tracking-wide text-[#3E8F96]">
                  Product {index + 1}
                </p>
                <button
                  type="button"
                  onClick={() => removeRow(row.id)}
                  aria-label={`Remove product row ${index + 1}`}
                  className="inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-medium text-red-600 hover:bg-red-50"
                >
                  <Trash2 className="size-3.5" /> Remove
                </button>
              </div>

              <div className="grid gap-4 sm:grid-cols-2">
                <div>
                  <label htmlFor={`product-${row.id}`} className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
                    Product
                  </label>
                  <select
                    id={`product-${row.id}`}
                    value={row.productId}
                    onChange={(event) => updateRow(row.id, {
                      productId: event.target.value,
                      variantId: "",
                      variants: [],
                      variantsLoading: Boolean(event.target.value),
                    })}
                    disabled={loadingProducts}
                    className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none focus:border-[#3E8F96] disabled:bg-[#f5f5f5]"
                  >
                    <option value="">{loadingProducts ? "Loading products..." : "Select product"}</option>
                    {products.map((product) => (
                      <option key={product.id} value={product.id}>{product.name}</option>
                    ))}
                  </select>
                </div>

                <div>
                  <label htmlFor={`variant-${row.id}`} className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
                    Strength / Pack
                  </label>
                  <select
                    id={`variant-${row.id}`}
                    value={row.variantId}
                    onChange={(event) => updateRow(row.id, { variantId: event.target.value })}
                    disabled={!row.productId || row.variantsLoading || row.variants.length === 0}
                    className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none focus:border-[#3E8F96] disabled:bg-[#f5f5f5]"
                  >
                    <option value="">
                      {!row.productId ? "Select product first" : row.variantsLoading ? "Loading variants..." : row.variants.length ? "Select strength / pack" : "No variants available"}
                    </option>
                    {row.variants.map((variant) => (
                      <option key={variant.id} value={variant.id}>
                        {[variant.strength, variant.packSize].filter(Boolean).join(" - ") || `Variant #${variant.id}`}
                      </option>
                    ))}
                  </select>
                </div>

                <div>
                  <label htmlFor={`quantity-${row.id}`} className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
                    Quantity
                  </label>
                  <input
                    id={`quantity-${row.id}`}
                    type="number"
                    min="1"
                    step="1"
                    inputMode="numeric"
                    value={row.quantity}
                    onChange={(event) => updateRow(row.id, { quantity: event.target.value })}
                    disabled={!row.variantId}
                    className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none focus:border-[#3E8F96] disabled:bg-[#f5f5f5]"
                  />
                </div>

                <div>
                  <label htmlFor={`item-message-${row.id}`} className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
                    Product Requirement (Optional)
                  </label>
                  <input
                    id={`item-message-${row.id}`}
                    value={row.message}
                    onChange={(event) => updateRow(row.id, { message: event.target.value })}
                    placeholder="Specific requirement for this product"
                    className="h-11 w-full rounded-lg border border-[#dfe4e3] bg-white px-3 text-sm text-[#1B2A4A] outline-none focus:border-[#3E8F96]"
                  />
                </div>
              </div>
            </div>
          ))}
        </div>
      </div>

      <div className="mt-5">
        <label htmlFor="message" className="mb-1.5 block text-sm font-medium text-[#1B2A4A]">
          Additional Enquiry Details
        </label>
        <textarea
          id="message"
          name="message"
          rows={4}
          value={message}
          onChange={(event) => setMessage(event.target.value)}
          placeholder="Tell us about your overall requirements..."
          className="w-full resize-none rounded-lg border border-[#dfe4e3] bg-white px-3 py-3 text-sm leading-6 text-[#1B2A4A] outline-none placeholder:text-[#999] focus:border-[#3E8F96]"
        />
      </div>

      {error && (
        <div className="mt-5 rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-700">
          {error}
        </div>
      )}

      {success && (
        <div className="mt-6 rounded-2xl border border-green-200 bg-green-50 p-6 text-center">
          <div className="mx-auto flex size-14 items-center justify-center rounded-full bg-green-100">
            <CheckCircle2 className="size-8 text-green-600" />
          </div>
          <h3 className="mt-4 text-xl font-semibold text-[#1B2A4A]">Thank You!</h3>
          <p className="mt-2 text-sm leading-6 text-[#595959]">
            Your enquiry has been submitted successfully.
          </p>
          <p className="mt-4 text-sm font-medium text-green-700">{success}</p>
        </div>
      )}

      <div className="mt-6 flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <p className="text-xs leading-5 text-[#777]">
          Fields marked with * are required.
        </p>
        <Button
          type="submit"
          size="lg"
          disabled={submitting}
          className="h-11 rounded-lg bg-[#F5821F] px-6 text-white hover:bg-[#df7115] disabled:cursor-not-allowed disabled:opacity-60"
        >
          {submitting ? "Sending..." : "Send Enquiry"}
          {!submitting && <Send className="size-4" />}
        </Button>
      </div>
    </form>
  );
}
