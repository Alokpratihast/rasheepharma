const IMAGE_MAP: Record<string, string> = {
  "tablet": "tablet",
  "syrup": "syrup",
  "capsule": "capsule",
  "ointment": "ointment",
  "eye drops": "eye-drops",
  "eye / ear drops": "eye-ear-drops",
  "diagnostic test kit": "diagnostic-kit",
  "cream": "cream",
  "softgel capsule": "softgel",
  "lotion": "lotion",
  "soap": "soap",
  "liquid / drink (tetra pak)": "tetra-pak",
};

function normalize(value: string) {
  return value.toLowerCase().replace(/[-_]+/g, " ").replace(/\s+/g, " ").trim();
}

export function getCategoryImage(name: string): string | null {
  const file = IMAGE_MAP[normalize(name)];
  return file ? `/images/categories/${file}.png` : null;
}