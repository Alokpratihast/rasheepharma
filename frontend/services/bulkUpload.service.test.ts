import { afterEach, describe, expect, it, vi } from "vitest";

const apiClientMock = vi.hoisted(() => vi.fn());

vi.mock("@/lib/api/client", () => ({
  apiClient: apiClientMock,
}));

import { bulkUploadService } from "@/services/bulkUpload.service";

const CHUNK_SIZE = 8 * 1024 * 1024;

const excelTarget = {
  fileName: "products.xlsx",
  fileType: "Excel" as const,
  fileSize: CHUNK_SIZE + 1,
  blobName: "11111111111111111111111111111111.xlsx",
  uploadUrl: "/admin/bulk-upload/files/11111111111111111111111111111111.xlsx",
};

afterEach(() => {
  vi.clearAllMocks();
});

describe("bulkUploadService chunk upload", () => {
  it("uploads chunks before completing the bulk upload job", async () => {
    apiClientMock.mockImplementation(async (endpoint: string) => {
      if (endpoint.endsWith("/targets")) {
        return { excelFile: excelTarget, images: [] };
      }

      if (endpoint.endsWith("/complete")) {
        return { jobId: 42 };
      }

      return null;
    });

    const progress = vi.fn();

    const excelFile = new File(
      [new Uint8Array(CHUNK_SIZE + 1)],
      "products.xlsx",
      {
        type: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
      },
    );

    const result = await bulkUploadService.upload(
      excelFile,
      [],
      progress,
    );

    expect(result).toEqual({ jobId: 42 });

    // targets + 2 chunks + complete
    expect(apiClientMock).toHaveBeenCalledTimes(4);

    const calls = apiClientMock.mock.calls;

    expect(calls[0][0]).toBe("/admin/bulk-upload/targets");

    expect(calls[1][0]).toBe(
      `${excelTarget.uploadUrl}/chunks/0?fileSize=${excelTarget.fileSize}`,
    );

    expect(calls[2][0]).toBe(
      `${excelTarget.uploadUrl}/chunks/1?fileSize=${excelTarget.fileSize}`,
    );

    expect(calls[1][1].method).toBe("PUT");
    expect(calls[2][1].method).toBe("PUT");

    // First chunk = 8 MiB, second chunk = 1 byte.
    expect(calls[1][1].body.size).toBe(CHUNK_SIZE);
    expect(calls[2][1].body.size).toBe(1);

    // Complete must be called after both chunks.
    expect(calls[3][0]).toBe("/admin/bulk-upload/complete");
    expect(calls[3][1].method).toBe("POST");

    expect(progress).toHaveBeenLastCalledWith(100);
  });
});
