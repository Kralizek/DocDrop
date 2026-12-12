// Adapts Blazor's OIDC client to Cognito (and to Floci's Cognito emulation locally):
//  - loads the discovery document once and hands it to the client, so a MetadataUrl override works and
//    the client makes no discovery request of its own;
//  - fails silent sign-in fast: Cognito refuses to be framed, so the hidden-iframe attempt would only
//    wait for its timeout;
//  - signs out in two steps: Blazor's local sign-out first, then Cognito's hosted /logout
//    (Cognito does not return OIDC logout state, so the client cannot run that flow itself).
(() => {
  const initialize = AuthenticationService.init;
  let initialization;
  let logoutUrl;

  AuthenticationService.init = (settings, options) => {
    initialization ??= (async () => {
      const metadataUrl = settings.metadataUrl ||
        `${settings.authority.replace(/\/$/, "")}/.well-known/openid-configuration`;
      const response = await fetch(metadataUrl);
      if (!response.ok) {
        throw new Error(`Could not load the identity provider metadata (${response.status}).`);
      }

      const metadata = await response.json();

      // Cognito's hosted sign-out lives next to the authorize endpoint: .../oauth2/authorize -> .../logout
      logoutUrl = new URL(metadata.end_session_endpoint ?? metadata.authorization_endpoint.replace(/oauth2\/authorize$/, "logout"));
      logoutUrl.search = "";
      logoutUrl.searchParams.set("client_id", settings.client_id);
      logoutUrl.searchParams.set("logout_uri", document.baseURI);

      settings.metadata = { ...metadata, end_session_endpoint: undefined };
      settings.silentRequestTimeout = 1;
      return initialize.call(AuthenticationService, settings, options);
    })();

    return initialization;
  };

  window.CognitoAuthentication = {
    async signOutAtProvider() {
      await initialization;
      window.location.replace(logoutUrl.href);
    }
  };
})();
