/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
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

using System.Security.Cryptography;

using NUnit.Framework;

using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.protocols.WWCP.ChargingTickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.ChargingTickets
{

    /// <summary>
    /// The challenge a station answers an app's nonce with (white paper
    /// "Charging Tickets", section 10.5): signed by the station key, followed
    /// to the CPO's root through "x5chain", and still signed - without a
    /// chain - while the key has no certificate.
    /// </summary>
    [TestFixture]
    public class StationChallengeTests
    {

        #region Data

        private const           String          StationId  = "DE*GEF*S2";
        private static readonly String[]        EVSEs      = [ "DE*GEF*E2*1", "DE*GEF*E2*2" ];
        private static readonly DateTimeOffset  Now        = new (2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        private static readonly SecureRandom    random     = new ();
        private static          Int64           serial     = 1;

        #endregion

        #region (private static) KeyPair() / Certificate(...)

        private static AsymmetricCipherKeyPair KeyPair()
        {
            var generator = new ECKeyPairGenerator("EC");
            generator.Init(new ECKeyGenerationParameters(SecObjectIdentifiers.SecP256r1, random));
            return generator.GenerateKeyPair();
        }

        private static X509Certificate Certificate(String                  Subject,
                                                   AsymmetricKeyParameter  PublicKey,
                                                   String                  Issuer,
                                                   AsymmetricKeyParameter  IssuerKey,
                                                   Boolean                 CA)
        {

            var generator = new X509V3CertificateGenerator();
            generator.SetSerialNumber (BigInteger.ValueOf(Interlocked.Increment(ref serial)));
            generator.SetIssuerDN     (new X509Name(Issuer));
            generator.SetSubjectDN    (new X509Name(Subject));
            generator.SetNotBefore    (new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            generator.SetNotAfter     (new DateTime(2028, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            generator.SetPublicKey    (PublicKey);

            if (CA)
            {
                generator.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(true));
                generator.AddExtension(X509Extensions.KeyUsage,         true, new KeyUsage(KeyUsage.KeyCertSign | KeyUsage.CrlSign));
            }
            else
                generator.AddExtension(X509Extensions.KeyUsage,         true, new KeyUsage(KeyUsage.DigitalSignature));

            return generator.Generate(new Asn1SignatureFactory("SHA256WITHECDSA", IssuerKey, random));

        }

        #endregion


        #region WithItsCertificate_ItIsFollowedToTheCPOsRoot()

        [Test]
        public void WithItsCertificate_ItIsFollowedToTheCPOsRoot()
        {

            var root      = KeyPair();
            var rootCert  = Certificate("CN=CPO root DE*GEF", root.Public, "CN=CPO root DE*GEF", root.Private, CA: true);
            var station   = KeyPair();
            var leaf      = Certificate("CN=DE*GEF*S2",       station.Public, "CN=CPO root DE*GEF", root.Private, CA: false);

            var nonce     = RandomNumberGenerator.GetBytes(16);
            var challenge = RandomNumberGenerator.GetBytes(16);

            var made      = StationChallenge.Sign(StationId, EVSEs, Now, nonce, challenge, station.Private, [ leaf ]);

            Assert.That(StationChallenge.TryParse(made.Bytes, out var read, out var error), Is.True, error);

            Assert.That(read!.Station,                Is.EqualTo(StationId));
            Assert.That(read. EVSEs,                  Is.EqualTo(EVSEs));
            Assert.That(read. At,                     Is.EqualTo(Now));
            Assert.That(read. Nonce,                  Is.EqualTo(nonce));
            Assert.That(read. Challenge,              Is.EqualTo(challenge));
            Assert.That(read. Answers(nonce),         Is.True);
            Assert.That(read. Answers(RandomNumberGenerator.GetBytes(16)), Is.False, "a challenge answers the one nonce it was given for");
            Assert.That(read. CertificateChain,       Is.Not.Null);
            Assert.That(read. Message.ProtectedHeader.TryGet(COSEHeaderLabel.X5Chain, out _), Is.True, "the chain is protected, as section 10.5 says");

            Assert.That(read. IsSignedFor([ rootCert ], out var signer, out error, Now), Is.True, error);
            Assert.That(signer!.SubjectDN.ToString(), Is.EqualTo("CN=DE*GEF*S2"));
            Assert.That(read. IsSignedBy(station.Public), Is.True);

        }

        #endregion

        #region AnotherCPOsRoot_DoesNotVouchForIt()

        [Test]
        public void AnotherCPOsRoot_DoesNotVouchForIt()
        {

            var root      = KeyPair();
            var other     = KeyPair();
            var otherCert = Certificate("CN=Another CPO", other.Public, "CN=Another CPO", other.Private, CA: true);
            var station   = KeyPair();
            var leaf      = Certificate("CN=DE*GEF*S2", station.Public, "CN=CPO root DE*GEF", root.Private, CA: false);

            var made      = StationChallenge.Sign(StationId, EVSEs, Now, RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), station.Private, [ leaf ]);

            Assert.That(StationChallenge.TryParse(made.Bytes, out var read, out var error), Is.True, error);
            Assert.That(read!.IsSignedFor([ otherCert ], out _, out error, Now), Is.False);
            Assert.That(error, Is.Not.Null);

        }

        #endregion

        #region WithoutACertificate_ItIsSignedAllTheSame()

        [Test]
        public void WithoutACertificate_ItIsSignedAllTheSame()
        {

            var station   = KeyPair();
            var kid       = SHA256.HashData(SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(station.Public).GetEncoded());

            var made      = StationChallenge.Sign(StationId, EVSEs, Now, RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), station.Private, null, kid);

            Assert.That(StationChallenge.TryParse(made.Bytes, out var read, out var error), Is.True, error);
            Assert.That(read!.CertificateChain,           Is.Null);
            Assert.That(read. KeyIdentifier,              Is.EqualTo(kid));
            Assert.That(read. IsSignedBy(station.Public), Is.True);
            Assert.That(read. IsSignedBy(KeyPair().Public), Is.False, "another key did not sign it");
            Assert.That(read. IsSignedFor([], out _, out error), Is.False);
            Assert.That(error, Does.Contain("without a certificate"));

        }

        #endregion

        #region AChangedPayload_IsNoLongerSigned()

        [Test]
        public void AChangedPayload_IsNoLongerSigned()
        {

            var station   = KeyPair();
            var made      = StationChallenge.Sign(StationId, EVSEs, Now, RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16), station.Private);

            // The same message with "DE*GEF*S2" turned into "DE*GEF*S3".
            var bytes     = made.Bytes;
            var at        = bytes.AsSpan().IndexOf("DE*GEF*S2"u8);
            Assert.That(at, Is.GreaterThan(0));
            bytes[at + 8] = (Byte) '3';

            Assert.That(StationChallenge.TryParse(bytes, out var read, out var error), Is.True, error);
            Assert.That(read!.Station,                    Is.EqualTo("DE*GEF*S3"));
            Assert.That(read. IsSignedBy(station.Public), Is.False);

        }

        #endregion

        #region WhatIsNoStationChallenge_IsRefused()

        [Test]
        public void WhatIsNoStationChallenge_IsRefused()
        {

            var station = KeyPair();

            // Another type, signed by the same key.
            var other   = COSESign1.Sign(CBORValue.FromMap([
                                             new ("typ",        "StartRequest"),
                                             new ("v",          1),
                                             new ("station",    StationId),
                                             new ("at",         Now.ToUnixTimeSeconds()),
                                             new ("nonce",      RandomNumberGenerator.GetBytes(16)),
                                             new ("challenge",  RandomNumberGenerator.GetBytes(16))
                                         ]).ToByteArray(),
                                         station.Private,
                                         COSEAlgorithm.ES256).ToByteArray();

            Assert.That(StationChallenge.TryParse(other, out _, out var error), Is.False);
            Assert.That(error, Does.Contain("StationChallenge"));

            // A challenge of 8 bytes.
            Assert.Throws<ArgumentException>(() => StationChallenge.Sign(StationId, EVSEs, Now, RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(8), station.Private));

            // Not COSE at all.
            Assert.That(StationChallenge.TryParse([ 1, 2, 3 ], out _, out error), Is.False);

        }

        #endregion

    }

}
