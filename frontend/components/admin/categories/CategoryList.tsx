
"use client";

import { useEffect, useMemo, useState } from "react";
import Link from "next/link";
import { categoryService } from "@/services/category.service";
import { getApiAssetUrl } from "@/lib/api/client";
import type { Category } from "@/types/category";
import { Pagination } from "@/components/admin/Pagination";

export function CategoryList() {
  const [items, setItems] = useState<Category[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [filter, setFilter] = useState("all");
  const [busy, setBusy] = useState<number | null>(null);
  const [page, setPage] = useState(1);
  const [size, setSize] = useState(25);

  const reload = async () => {
    setItems(await categoryService.getAll());
  };

  useEffect(() => {
    let isActive = true;

    categoryService.getAll()
      .then((categories) => {
        if (isActive) setItems(categories);
      })
      .catch(() => {
        if (isActive) setError("Could not load categories.");
      })
      .finally(() => {
        if (isActive) setLoading(false);
      });

    return () => {
      isActive = false;
    };
  }, []);

  const filtered = useMemo(
    () =>
      items.filter(
        (x) =>
          filter === "all" ||
          (filter === "uploaded" ? !!x.imageUrl : !x.imageUrl)
      ),
    [items, filter]
  );

  const pages = Math.max(1, Math.ceil(filtered.length / size));
  const current = Math.min(page, pages);

  const visible = filtered.slice(
    (current - 1) * size,
    current * size
  );

  const upload = async (category: Category, file?: File) => {
    if (!file) return;

    if (!["image/jpeg", "image/png"].includes(file.type)) {
      setError("Only JPG, JPEG and PNG files are accepted.");
      return;
    }

    if (file.size > 5 * 1024 * 1024) {
      setError("Maximum image size is 5 MB.");
      return;
    }

    try {
      setBusy(category.id);
      setError(null);

      await categoryService.uploadImage(category.id, file);
      await reload();
    } catch (e) {
      setError(
        e instanceof Error ? e.message : "Upload failed."
      );
    } finally {
      setBusy(null);
    }
  };

  const remove = async (category: Category) => {
    if (!confirm("Remove category image?")) return;

    try {
      setBusy(category.id);
      setError(null);

      await categoryService.removeImage(category.id);
      await reload();
    } catch (e) {
      setError(
        e instanceof Error ? e.message : "Remove failed."
      );
    } finally {
      setBusy(null);
    }
  };

  const del = async (category: Category) => {
    if (!confirm(`Delete category "${category.name}"?`)) return;

    try {
      setBusy(category.id);
      setError(null);

      await categoryService.delete(category.id);

      setItems((previous) =>
        previous.filter((item) => item.id !== category.id)
      );
    } catch (e) {
      setError(
        e instanceof Error ? e.message : "Delete failed."
      );
    } finally {
      setBusy(null);
    }
  };

  return (
    <main className="min-h-screen bg-[#f5f7f6] p-6">
      <div className="mx-auto max-w-7xl">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div>
            <h1 className="text-3xl font-semibold text-[#1B2A4A]">
              Categories
            </h1>
            <p className="mt-2 text-sm text-[#595959]">
              Manage categories, subcategories and images.
            </p>
          </div>

          <Link
            href="/admin/categories/new"
            className="rounded-lg bg-[#1B2A4A] px-4 py-2.5 text-sm text-white"
          >
            Add Category
          </Link>
        </div>

        <div className="mt-6 flex flex-wrap justify-between gap-3 rounded-xl bg-white p-4">
          <p className="text-sm">
            Total <b>{items.length}</b>
            {" · "}
            Images uploaded{" "}
            <b>{items.filter((x) => x.imageUrl).length}</b>
          </p>

          <label className="flex items-center gap-2 text-sm">
            Image status

            <select
              value={filter}
              onChange={(e) => {
                setFilter(e.target.value);
                setPage(1);
              }}
              className="rounded border px-3 py-2"
            >
              <option value="all">All</option>
              <option value="uploaded">Image Uploaded</option>
              <option value="missing">Image Missing</option>
            </select>
          </label>
        </div>

        {error && (
          <p className="mt-4 rounded bg-red-50 p-3 text-sm text-red-700">
            {error}
          </p>
        )}

        {loading ? (
          <p className="mt-8 bg-white p-6">Loading...</p>
        ) : (
          <div className="mt-4 overflow-x-auto rounded-xl bg-white shadow-sm">
            <table className="w-full min-w-[950px] text-left">
              <thead className="bg-gray-50 text-xs uppercase text-gray-500">
                <tr>
                  <th className="p-4">Category</th>
                  <th className="p-4">Image</th>
                  <th className="p-4">Parent</th>
                  <th className="p-4">Status</th>
                  <th className="p-4 text-right">Actions</th>
                </tr>
              </thead>

              <tbody className="divide-y">
                {visible.map((category) => (
                  <tr key={category.id}>
                    <td className="p-4">
                      <b>{category.name}</b>
                      <p className="text-xs text-gray-400">
                        ID: {category.id} · {category.slug}
                      </p>
                    </td>

                    <td className="p-3">
                      <div className="flex items-center gap-3">
                        {category.imageUrl ? (
                          <img
                            src={
                              getApiAssetUrl(category.imageUrl) ?? ""
                            }
                            alt={category.name}
                            className="h-14 w-16 rounded object-cover"
                          />
                        ) : (
                          <div className="flex h-14 w-16 items-center justify-center rounded bg-gray-100 text-xs text-gray-400">
                            No image
                          </div>
                        )}

                        <span className="text-xs">
                          {category.imageUrl
                            ? "Image Uploaded"
                            : "Image Missing"}
                        </span>
                      </div>
                    </td>

                    <td className="p-4 text-sm">
                      {category.parentCategoryName ?? "Root Category"}
                    </td>

                    <td className="p-4 text-sm">
                      {category.isActive ? "Active" : "Inactive"}
                    </td>

                    <td className="p-4">
                      <div className="flex justify-end gap-2">
                        <label
                          className={`rounded border px-3 py-2 text-xs ${
                            busy === category.id
                              ? "cursor-not-allowed opacity-50"
                              : "cursor-pointer"
                          }`}
                        >
                          {busy === category.id
                            ? "Saving..."
                            : category.imageUrl
                              ? "Replace image"
                              : "Upload image"}

                          <input
                            type="file"
                            accept=".jpg,.jpeg,.png,image/jpeg,image/png"
                            disabled={busy === category.id}
                            className="hidden"
                            onChange={(e) => {
                              void upload(
                                category,
                                e.target.files?.[0]
                              );
                              e.currentTarget.value = "";
                            }}
                          />
                        </label>

                        {category.imageUrl && (
                          <button
                            type="button"
                            disabled={busy === category.id}
                            onClick={() => void remove(category)}
                            className="rounded border px-3 py-2 text-xs disabled:opacity-50"
                          >
                            Remove
                          </button>
                        )}

                        <Link
                          href={`/admin/categories/${category.id}`}
                          className="rounded bg-[#1B2A4A] px-3 py-2 text-xs text-white"
                        >
                          Edit
                        </Link>

                        <button
                          type="button"
                          disabled={busy === category.id}
                          onClick={() => void del(category)}
                          className="rounded border border-red-200 px-3 py-2 text-xs text-red-600 disabled:opacity-50"
                        >
                          Delete
                        </button>
                      </div>
                    </td>
                  </tr>
                ))}

                {visible.length === 0 && (
                  <tr>
                    <td
                      colSpan={5}
                      className="p-8 text-center text-sm text-gray-500"
                    >
                      No categories found.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        )}

        {!loading && filtered.length > 0 && (
          <div className="mt-4">
            <Pagination
              page={current}
              pageSize={size}
              totalItems={filtered.length}
              itemLabel="categories"
              onPageChange={setPage}
              onPageSizeChange={(value) => {
                setSize(value);
                setPage(1);
              }}
            />
          </div>
        )}
      </div>
    </main>
  );
}
