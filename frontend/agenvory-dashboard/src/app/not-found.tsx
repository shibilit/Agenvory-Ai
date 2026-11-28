import Link from "next/link";
import { Button } from "@/components/ui/button";

export default function NotFound() {
  return (
    <div className="flex flex-col items-start gap-4">
      <div>
        <h1 className="text-xl font-semibold tracking-tight">Not here</h1>
        <p className="mt-1 text-sm text-muted-foreground">
          That page does not exist in this console.
        </p>
      </div>
      <Button asChild variant="outline">
        <Link href="/runs">Back to runs</Link>
      </Button>
    </div>
  );
}
