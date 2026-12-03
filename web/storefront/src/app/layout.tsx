import type { Metadata } from "next";
import Link from "next/link";
import { auth, signIn, signOut } from "@/lib/auth";
import "./globals.css";

export const metadata: Metadata = {
  title: "Shop",
  description: "The shop storefront: catalogue, cart and orders through the gateway.",
};

/** Signs the visitor in through Keycloak, then returns to the page they were on. */
async function signInAction() {
  "use server";
  await signIn("keycloak");
}

/** Ends the session. */
async function signOutAction() {
  "use server";
  await signOut();
}

export default async function RootLayout({ children }: { children: React.ReactNode }) {
  const session = await auth();

  return (
    <html lang="en">
      <body>
        <header className="site-header">
          <Link className="brand" href="/">
            Shop
          </Link>
          <nav>
            <Link href="/search">Search</Link>
            <Link href="/cart">Cart</Link>
            <Link href="/orders">Orders</Link>
          </nav>
          {session?.user ? (
            <form action={signOutAction} className="inline">
              <span className="meta">{session.user.name ?? session.user.email}</span>
              <button className="secondary" type="submit">
                Sign out
              </button>
            </form>
          ) : (
            <form action={signInAction} className="inline">
              <button type="submit">Sign in</button>
            </form>
          )}
        </header>
        <main>{children}</main>
      </body>
    </html>
  );
}
