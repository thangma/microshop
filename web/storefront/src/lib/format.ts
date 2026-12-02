/** Prices are VND (docs/CONTRACTS.md section 3): thousands separated, no decimals. */
export function formatMoney(value: number, currency: string): string {
  return `${new Intl.NumberFormat("en-US", {
    maximumFractionDigits: 0,
  }).format(value)} ${currency}`;
}

/** A UTC instant as the storefront shows it, always in the reader's locale. */
export function formatDate(value: string): string {
  return new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short" }).format(
    new Date(value),
  );
}
