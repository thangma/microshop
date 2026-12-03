import NextAuth from "next-auth";
import Keycloak from "next-auth/providers/keycloak";

/**
 * Auth.js against the `shop-web` client of the realm (deploy/keycloak/shop-realm.json): a public
 * client, so there is no secret and the authorization code flow is PKCE (S256) - the setting B4
 * asserts the realm refuses to bend.
 *
 * The access token lives in the session cookie (JWT strategy) for one reason: the storefront talks
 * to the BFF with the customer's own token, never with a service identity, so the gateway decides
 * what the caller may do exactly as it does for `shop-cli` or the mobile app.
 */
const issuer = process.env.AUTH_KEYCLOAK_ISSUER ?? "http://localhost:8180/realms/shop";

export const { handlers, auth, signIn, signOut } = NextAuth({
  providers: [
    Keycloak({
      issuer,
      clientId: process.env.AUTH_KEYCLOAK_ID ?? "shop-web",
      // A public client: nothing to authenticate with, and Auth.js must not send an empty secret.
      client: { token_endpoint_auth_method: "none" },
      checks: ["pkce", "state"],
    }),
  ],
  session: { strategy: "jwt" },
  callbacks: {
    // The JWT callback is where the provider's tokens arrive; only the access token is kept.
    jwt({ token, account }) {
      if (account?.access_token) {
        token.accessToken = account.access_token;
        token.expiresAt = account.expires_at;
      }

      return token;
    },
    session({ session, token }) {
      session.accessToken = typeof token.accessToken === "string" ? token.accessToken : undefined;

      return session;
    },
  },
  pages: {},
});
