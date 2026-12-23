import { NextResponse } from "next/server"

export const dynamic = "force-dynamic"

export function GET() {
  return NextResponse.json(
    { app: "CAPlayground", status: "ok" },
    { headers: { "Cache-Control": "no-store" } }
  )
}
