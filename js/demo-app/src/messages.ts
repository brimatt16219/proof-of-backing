/** What the customer reads (spec section 5). */
import type { Statement, VerificationReport } from "pob-verify";

const months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

/** Formats minor units with the currency's own decimals, such as 1,250.00 USD. */
export function formatAmount(amount: bigint, currency: string): string {
  const decimals = new Intl.NumberFormat("en", { style: "currency", currency }).resolvedOptions().maximumFractionDigits ?? 2;
  const unit = 10n ** BigInt(decimals);
  const whole = String(amount / unit).replace(/\B(?=(\d{3})+$)/g, ",");
  return decimals === 0 ? `${whole} ${currency}` : `${whole}.${String(amount % unit).padStart(decimals, "0")} ${currency}`;
}

/** The message for a report. */
export function messageOf(report: VerificationReport, statement: Statement | null, bankName: string | null): string {
  if (report.status === "INVALID" || statement === null || bankName === null) {
    return "Could not verify today's proof.";
  }
  const [, month, day] = statement.asOf.text.slice(0, 10).split("-");
  const date = `${months[Number(month) - 1]} ${Number(day)}`;
  const { adjustedCash, liabilities } = statement.reconciliation;
  switch (report.status) {
    case "PASS":
      return `Verified: your balance is included and fully backed at ${bankName} as of ${date}.`;
    case "WARN":
      return `Included as of ${date}, with notes: see the checks below.`;
    case "FAIL":
      return adjustedCash < liabilities
        ? `Not fully backed as of ${date}: shortfall of ${formatAmount(liabilities - adjustedCash, statement.currency)}. See the checks below.`
        : `Problems were found as of ${date}. See the checks below.`;
  }
}
