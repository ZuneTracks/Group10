using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Security.Credentials;

namespace Group10
{
    public sealed class TokenStore
    {
        private const string TokenResource = "Group10.GroupMe.AccessToken";
        private readonly PasswordVault vault = new PasswordVault();

        public string GetToken()
        {
            try
            {
                var credential = FindTokens().FirstOrDefault();
                if (credential == null) return null;
                credential.RetrievePassword();
                return credential.Password;
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The saved sign-in could not be read.", exception);
                return null;
            }
        }

        public void SaveToken(string token)
        {
            ClearToken();
            vault.Add(new PasswordCredential(TokenResource, "Group10", token));
        }

        public void ClearToken()
        {
            try
            {
                foreach (var credential in FindTokens())
                {
                    vault.Remove(credential);
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Error("The saved sign-in could not be removed.", exception);
            }
        }

        // FindAllByResource throws "Element not found" when the vault is empty, and under
        // .NET Native that surfaces as System.Exception rather than COMException.
        private IEnumerable<PasswordCredential> FindTokens()
        {
            return vault.RetrieveAll().Where(c => c.Resource == TokenResource).ToList();
        }
    }
}
