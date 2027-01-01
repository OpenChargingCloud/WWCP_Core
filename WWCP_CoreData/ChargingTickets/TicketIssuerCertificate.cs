/*
 * Copyright (c) 2014-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of WWCP Core <https://github.com/OpenChargingCloud/WWCP_Core>
 *
 * Licensed under the Affero GPL license, Version 3.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.gnu.org/licenses/agpl.html
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security.Certificates;
using Org.BouncyCastle.X509;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// A ticket issuer of an EMSP as a station holds it (white paper "Charging
    /// Tickets", sections 10.2 and 10.4): its certificate, the algorithm it
    /// signs with, and the "kid" its signatures name - the SHA-256 of the
    /// certificate.
    /// </summary>
    /// <remarks>
    /// A station is given an issuer as text - its algorithm, its kid as hex
    /// and its certificate as PEM - and believes it no further than the three
    /// agree: the kid has to be the SHA-256 of the certificate, and the
    /// algorithm the one of the certificate's key. An issuer's certificate is
    /// believed until its notAfter, and not after.
    /// </remarks>
    public sealed class TicketIssuerCertificate
    {

        #region Properties

        /// <summary>The algorithm the issuer signs with: the one of its certificate's key.</summary>
        public COSEAlgorithm           Algorithm      { get; }

        /// <summary>The "kid" its signatures name: the SHA-256 of its certificate.</summary>
        public Byte[]                  KeyId          { get; }

        /// <summary>The public key of its certificate.</summary>
        public AsymmetricKeyParameter  PublicKey      { get; }

        /// <summary>Until when its certificate is good.</summary>
        public DateTimeOffset          NotAfter       { get; }

        /// <summary>Its certificate, DER-encoded.</summary>
        public Byte[]                  Certificate    { get; }

        /// <summary>The kid as hex, upper case, as people compare it.</summary>
        public String                  Fingerprint
            => Convert.ToHexString(KeyId);

        #endregion

        #region Constructor(s)

        private TicketIssuerCertificate(COSEAlgorithm           Algorithm,
                                        Byte[]                  KeyId,
                                        AsymmetricKeyParameter  PublicKey,
                                        DateTimeOffset          NotAfter,
                                        Byte[]                  Certificate)
        {
            this.Algorithm    = Algorithm;
            this.KeyId        = KeyId;
            this.PublicKey    = PublicKey;
            this.NotAfter     = NotAfter;
            this.Certificate  = Certificate;
        }

        #endregion


        #region IsValid(Now)

        /// <summary>
        /// Whether its certificate is not over at the given time.
        /// </summary>
        public Boolean IsValid(DateTimeOffset Now)
            => Now < NotAfter;

        #endregion

        #region (static) TryParse(Algorithm, KeyId, PEM, out Issuer, out Error)

        /// <summary>
        /// A ticket issuer as SetTicketIssuers names it: the name of its
        /// algorithm ("ML-DSA-44-Ed25519" or "ES256"), its kid as hex, and its
        /// certificate as PEM. Refused where the kid is not the SHA-256 of
        /// the certificate, or the algorithm not the one of its key.
        /// </summary>
        public static Boolean TryParse(String                                             Algorithm,
                                       String                                             KeyId,
                                       String                                             PEM,
                                       [NotNullWhen(true)]  out TicketIssuerCertificate?  Issuer,
                                       [NotNullWhen(false)] out String?                   Error)
        {

            Issuer = null;

            if (!TicketAlgorithms.TryParse(Algorithm, out var algorithm))
            {
                Error = $"A ticket issuer signs with {TicketAlgorithms.Names(TicketAlgorithms.Known)}, not with \"{Algorithm}\".";
                return false;
            }

            Byte[] der;

            try
            {

                var text   = PEM.Trim();
                var begin  = text.IndexOf("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal);
                var end    = text.IndexOf("-----END CERTIFICATE-----",   StringComparison.Ordinal);

                if (begin < 0 || end < begin)
                {
                    Error = "A ticket issuer's certificate is one PEM \"CERTIFICATE\".";
                    return false;
                }

                der = Convert.FromBase64String(text[(begin + "-----BEGIN CERTIFICATE-----".Length)..end]);

            }
            catch (FormatException)
            {
                Error = "A ticket issuer's certificate is one PEM \"CERTIFICATE\": its Base64 could not be read.";
                return false;
            }

            Org.BouncyCastle.X509.X509Certificate certificate;

            try
            {
                certificate = new X509CertificateParser().ReadCertificate(der)
                                  ?? throw new FormatException("no certificate");
            }
            catch (Exception e) when (e is CertificateException or FormatException or IOException or ArgumentException or InvalidCastException)
            {
                Error = $"A ticket issuer's certificate could not be read: {e.Message}";
                return false;
            }

            var keyId = SHA256.HashData(der);

            if (!String.Equals(Convert.ToHexString(keyId), KeyId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Error = $"A ticket issuer's \"kid\" is the SHA-256 of its certificate: {Convert.ToHexString(keyId)}, not {KeyId.Trim()}.";
                return false;
            }

            if (!TicketAlgorithms.TryReadPublicKey(certificate.SubjectPublicKeyInfo, out var ofTheKey, out var publicKey))
            {
                Error = $"A ticket issuer's certificate is of a key of {TicketAlgorithms.Names(TicketAlgorithms.Known)}.";
                return false;
            }

            if (ofTheKey != algorithm)
            {
                Error = $"A ticket issuer said to sign with {algorithm.Name} has a key of {ofTheKey.Name} in its certificate.";
                return false;
            }

            Issuer  = new TicketIssuerCertificate(
                          algorithm,
                          keyId,
                          publicKey,
                          new DateTimeOffset(DateTime.SpecifyKind(certificate.NotAfter.ToUniversalTime(), DateTimeKind.Utc)),
                          der
                      );

            Error   = null;
            return true;

        }

        #endregion

        #region (static) AsVerifiers(Issuers)

        /// <summary>
        /// The issuers as TicketStatusList.TryVerify takes them.
        /// </summary>
        public static IEnumerable<(AsymmetricKeyParameter Key, COSEAlgorithm Algorithm, Byte[] KeyId)> AsVerifiers(IEnumerable<TicketIssuerCertificate> Issuers)
            => Issuers.Select(issuer => (issuer.PublicKey, issuer.Algorithm, issuer.KeyId));

        #endregion

        public override String ToString()
            => $"{Algorithm.Name} {Fingerprint}, until {NotAfter:yyyy-MM-dd}";

    }

}
