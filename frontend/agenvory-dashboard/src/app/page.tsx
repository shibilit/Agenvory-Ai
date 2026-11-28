import { redirect } from "next/navigation";

/**
 * Runs are what this console is for, so the root goes there rather than to an overview
 * that would only restate the nav.
 */
export default function Home() {
  redirect("/runs");
}
