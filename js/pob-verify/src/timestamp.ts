/** RFC 3339 timestamps with whole seconds and an offset. */
import { PobError } from "./core.ts";

const shape = /^([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2}):([0-9]{2}):([0-9]{2})(?:Z|([+-])([0-9]{2}):([0-9]{2}))$/;
const endOfYear9999 = 253402300800;
const secondsPerDay = 86400;

/** The original text is kept, because it is hashed as written. */
export class Timestamp {
  readonly text: string;

  /** Seconds since 1970. */
  readonly unixSeconds: number;

  /** The written offset. */
  readonly offsetSeconds: number;

  private constructor(text: string, unixSeconds: number, offsetSeconds: number) {
    this.text = text;
    this.unixSeconds = unixSeconds;
    this.offsetSeconds = offsetSeconds;
  }

  /** Parses strictly, or returns null. Fractions, lowercase letters and the unknown offset -00:00 are refused. */
  static tryParse(text: string): Timestamp | null {
    const match = shape.exec(text);
    if (match === null || text.endsWith("-00:00")) {
      return null;
    }
    const [year, month, day, hour, minute, second] = match.slice(1, 7).map(Number) as [number, number, number, number, number, number];
    const offsetHours = Number(match[8] ?? 0);
    const offsetMinutes = Number(match[9] ?? 0);
    const local = new Date(Date.UTC(2000, 0, 1, hour, minute, second));
    local.setUTCFullYear(year, month - 1, day);
    const offset = (match[7] === "-" ? -1 : 1) * (offsetHours * 60 + offsetMinutes) * 60;
    const unix = local.getTime() / 1000 - offset;
    const valid =
      local.getUTCFullYear() === year && local.getUTCMonth() === month - 1 && local.getUTCDate() === day &&
      hour < 24 && minute < 60 && second < 60 && offsetMinutes < 60 && Math.abs(offset) <= 14 * 3600 &&
      unix >= 0 && unix < endOfYear9999;
    return valid ? new Timestamp(text, unix, offset) : null;
  }

  /** Reads the time given by a caller. A `Date` is written in UTC; fractions of a second are dropped. */
  static fromNow(now: Date | string): Timestamp {
    const text = typeof now === "string" ? now : `${new Date(Math.floor(now.getTime() / 1000) * 1000).toISOString().slice(0, 19)}+00:00`;
    const value = Timestamp.tryParse(text);
    if (value === null) {
      throw new PobError("format.timestamp", "Expected an RFC 3339 timestamp with whole seconds and an offset, from 1970 on.");
    }
    // Z is written as +00:00, as the .NET verifier does.
    return text.endsWith("Z") ? new Timestamp(`${text.slice(0, -1)}+00:00`, value.unixSeconds, 0) : value;
  }

  /** The number of days since 1970 of the calendar date at an offset, the written one by default. */
  dayNumber(offsetSeconds = this.offsetSeconds): number {
    return Math.floor((this.unixSeconds + offsetSeconds) / secondsPerDay);
  }
}
