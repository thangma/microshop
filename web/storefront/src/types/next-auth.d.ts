import "next-auth";

/** The access token the BFF expects, carried by the session cookie rather than a client store. */
declare module "next-auth" {
  interface Session {
    accessToken?: string;
  }
}

declare module "next-auth/jwt" {
  interface JWT {
    accessToken?: string;
    expiresAt?: number;
  }
}
