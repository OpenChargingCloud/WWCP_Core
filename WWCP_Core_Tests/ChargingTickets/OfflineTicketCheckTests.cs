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
    /// A station offline decides on a ticket by itself (white paper "Charging
    /// Tickets", section 10): the seven checks of section 10.8, each refusal
    /// of section 10.7, the limits narrowed and not refused, the start request
    /// of version 2 with the station's challenge, a status list taken only
    /// when it is later and signed by an issuer the station holds, and an
    /// issuer believed only where its kid, its algorithm and its certificate
    /// agree.
    /// </summary>
    [TestFixture]
    public class OfflineTicketCheckTests
    {

        #region Data

        private const           String          EMSP       = "DE*GDF";
        private const           String          EVSE1      = "DE*GEF*E2*1";

        private static readonly DateTimeOffset  Now        = new (2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset  ListIat    = new (2027, 1, 1,  0, 0, 0, TimeSpan.Zero);

        private static readonly SecureRandom    random     = new ();
        private static          Int64           serial     = 1;

        private Issuer          issuer      = null!;
        private Issuer          otherIssuer = null!;
        private TicketKey       ticketKey   = null!;
        private Station         station     = null!;
        private Byte[]          challenge   = null!;

        #endregion

        #region (private) Issuer, TicketKey, Station

        private sealed record Issuer(COSEAlgorithm            Algorithm,
                                     AsymmetricKeyParameter   PrivateKey,
                                     String                   PEM,
                                     String                   KeyIdHex,
                                     TicketIssuerCertificate  Held);

        private sealed record TicketKey(COSEAlgorithm           Algorithm,
                                        AsymmetricKeyParameter  PrivateKey,
                                        COSEKey                 PublicKey);

        private sealed class Station : IOfflineTicketHolder
        {

            public String                                                CPO      { get; set; } = "DE*GEF";
            public String?                                               Country  { get; set; } = "DE";
            public List<OfflineTicketEVSE>                               Own      { get; }      = [ new (EVSE1, [ "AC_3_PHASE" ]), new ("DE*GEF*E2*2", [ "AC_3_PHASE" ]) ];
            public Dictionary<String, List<TicketIssuerCertificate>>     Issuers  { get; }      = [];
            public Dictionary<String, TicketStatusList>                  Lists    { get; }      = [];
            public HashSet<String>                                       Started  { get; }      = [];
            public Dictionary<String, StationTicketLimits>                      Limits   { get; }      = [];

            public IEnumerable<OfflineTicketEVSE>        EVSEs                       => Own;
            public IEnumerable<TicketIssuerCertificate>  IssuersOf    (String EMSP)  => Issuers.TryGetValue(EMSP, out var issuers) ? issuers : [];
            public TicketStatusList?                     StatusListOf (String EMSP)  => Lists.  TryGetValue(EMSP, out var list)    ? list    : null;
            public Boolean                               WasStartedOn (Byte[] Id)    => Started.Contains(Convert.ToHexString(Id));
            public StationTicketLimits?                         LimitsOf     (String EMSP)  => Limits. TryGetValue(EMSP, out var limits)  ? limits  : null;

        }

        #endregion

        #region (private static) MakeIssuer(Algorithm, NotAfter)

        private static Issuer MakeIssuer(COSEAlgorithm   Algorithm,
                                         DateTimeOffset  NotAfter)
        {

            AsymmetricKeyParameter  privateKey;
            SubjectPublicKeyInfo    publicKeyInfo;

            if (Algorithm == COSEAlgorithm.MLDsa44Ed25519)
            {
                var made       = CompositeMLDsaPrivateKeyParameters.Generate(CompositeMLDsaParameters.MLDsa44Ed25519, random);
                privateKey     = made;
                publicKeyInfo  = made.GetPublicKey().ToSubjectPublicKeyInfo();
            }
            else
            {
                var generator  = new ECKeyPairGenerator("EC");
                generator.Init(new ECKeyGenerationParameters(SecObjectIdentifiers.SecP256r1, random));
                var pair       = generator.GenerateKeyPair();
                privateKey     = pair.Private;
                publicKeyInfo  = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(pair.Public);
            }

            var name       = new X509Name("CN=Ticket issuer of DE*GDF");
            var generator509 = new X509V3CertificateGenerator();
            generator509.SetSerialNumber          (BigInteger.ValueOf(Interlocked.Increment(ref serial)));
            generator509.SetIssuerDN              (name);
            generator509.SetSubjectDN             (name);
            generator509.SetNotBefore             (new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            generator509.SetNotAfter              (NotAfter.UtcDateTime);
            generator509.SetSubjectPublicKeyInfo  (publicKeyInfo);

            var der        = generator509.Generate(privateKey is CompositeMLDsaPrivateKeyParameters composite
                                                       ? new CompositeMLDsaX509.SignatureFactory(composite, random)
                                                       : new Asn1SignatureFactory("SHA256WITHECDSA", privateKey, random)).GetEncoded();

            var pem        = "-----BEGIN CERTIFICATE-----\n" +
                             Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks) +
                             "\n-----END CERTIFICATE-----\n";

            var kid        = Convert.ToHexString(SHA256.HashData(der));

            Assert.That(TicketIssuerCertificate.TryParse(Algorithm.Name, kid, pem, out var held, out var error), Is.True, error);

            return new Issuer(Algorithm, privateKey, pem, kid, held!);

        }

        #endregion

        #region (private static) MakeTicketKey(Algorithm)

        private static TicketKey MakeTicketKey(COSEAlgorithm Algorithm)
        {

            if (Algorithm == COSEAlgorithm.MLDsa44Ed25519)
            {
                var made = CompositeMLDsaPrivateKeyParameters.Generate(CompositeMLDsaParameters.MLDsa44Ed25519, random);
                return new TicketKey(Algorithm, made, COSEKey.From(made).ToPublicCOSEKey());
            }

            var generator = new ECKeyPairGenerator("EC");
            generator.Init(new ECKeyGenerationParameters(SecObjectIdentifiers.SecP256r1, random));
            var pair      = generator.GenerateKeyPair();

            return new TicketKey(Algorithm, pair.Private, COSEKey.From((ECPrivateKeyParameters) pair.Private).ToPublicCOSEKey());

        }

        #endregion

        #region (private) TicketOf(...) / StartOf(...) / SignedList(...)

        private ChargingTicket Payload(Decimal?           MaxKW       = 22,
                                       UInt32?            MaxMinutes  = 120,
                                       Decimal?           MaxKWh      = 40,
                                       TicketConditions?  Conditions  = null,
                                       DateTimeOffset?    NotBefore   = null,
                                       DateTimeOffset?    NotAfter    = null,
                                       TicketKey?         Key         = null)

            => new (Id:          RandomNumberGenerator.GetBytes(16),
                    EMSP:        EMSP,
                    Key:         (Key ?? ticketKey).PublicKey,
                    NotBefore:   NotBefore ?? ListIat,
                    NotAfter:    NotAfter  ?? ListIat.AddDays(7),
                    MaxKW:       MaxKW,
                    MaxMinutes:  MaxMinutes,
                    MaxKWh:      MaxKWh,
                    Conditions:  Conditions,
                    Version:     3);

        /// <summary>A ticket as the EMSP issues it: signed by its own key, and by an issuer.</summary>
        private Byte[] TicketOf(ChargingTicket           Ticket,
                                TicketKey?               Key            = null,
                                Issuer?                  SignedBy       = null,
                                AsymmetricKeyParameter?  ForgedIssuer   = null,
                                Boolean                  IssuerSigns    = true)
        {

            var key      = Key      ?? ticketKey;
            var signer   = SignedBy ?? issuer;

            var message  = COSESign.Sign(Ticket.Encode(),
                                         key.PrivateKey,
                                         ChargingTicket.SignatureHeader(key.Algorithm, ChargingTicket.TicketKeyId),
                                         BodyProtectedHeader: ChargingTicket.BodyHeader);

            if (IssuerSigns)
                message  = message.AddSignature(ForgedIssuer ?? signer.PrivateKey,
                                                ChargingTicket.SignatureHeader(signer.Algorithm, Convert.FromHexString(signer.KeyIdHex)));

            return message.ToByteArray();

        }

        /// <summary>A start request of the given version, signed by the given ticket key.</summary>
        private Byte[] StartOf(Byte[]      Ticket,
                               Byte[]?     Challenge  = null,
                               String      EVSE       = EVSE1,
                               Int64       Version    = 2,
                               TicketKey?  SignedBy   = null)
        {

            var key      = SignedBy ?? ticketKey;

            var entries  = new List<KeyValuePair<CBORValue, CBORValue>> {
                               new ("typ",     TicketRequest.StartType),
                               new ("v",       Version),
                               new ("ticket",  SHA256.HashData(Ticket)),
                               new ("evse",    EVSE),
                               new ("at",      Now.ToUnixTimeSeconds()),
                               new ("nonce",   RandomNumberGenerator.GetBytes(16))
                           };

            if (Version == 2)
                entries.Add(new ("challenge", Challenge ?? challenge));

            return COSESign.Sign(CBORValue.FromMap(entries).ToByteArray(),
                                 key.PrivateKey,
                                 ChargingTicket.SignatureHeader(key.Algorithm, ChargingTicket.TicketKeyId),
                                 BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(TicketRequest.StartContentType)))).ToByteArray();

        }

        /// <summary>A status list, signed by the given issuer.</summary>
        private static Byte[] SignedList(TicketStatusList List, Issuer SignedBy)

            => COSESign.Sign(List.Encode(),
                             SignedBy.PrivateKey,
                             ChargingTicket.SignatureHeader(SignedBy.Algorithm, Convert.FromHexString(SignedBy.KeyIdHex)),
                             BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(TicketStatusList.ContentType)))).ToByteArray();

        private static TicketStatusList ListOf(params Byte[][] Revoked)
            => new (EMSP, ListIat, ListIat.AddDays(1), TicketStatusList.Sorted(Revoked));

        private OfflineTicketDecision Check(Byte[] Ticket, Byte[] Start, DateTimeOffset? At = null)
            => OfflineTicketCheck.Check(Ticket, Start, challenge, station, At ?? Now);

        private static void IsRefused(OfflineTicketDecision Decision, TicketRefusal Reason, String What)
        {
            Assert.That(Decision.Started, Is.False,          $"{What}: started");
            Assert.That(Decision.Reason,  Is.EqualTo(Reason), $"{What}: {Decision.Why}");
            Assert.That(Decision.Why,     Is.Not.Empty,       What);
        }

        #endregion


        #region SetUp

        [OneTimeSetUp]
        public void MakeTheIssuers()
        {
            issuer       = MakeIssuer(COSEAlgorithm.ES256, new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));
            otherIssuer  = MakeIssuer(COSEAlgorithm.ES256, new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));
        }

        [SetUp]
        public void MakeTheStation()
        {

            ticketKey  = MakeTicketKey(COSEAlgorithm.ES256);
            challenge  = RandomNumberGenerator.GetBytes(16);
            station    = new Station();

            station.Issuers[EMSP]  = [ issuer.Held ];
            station.Lists  [EMSP]  = ListOf();

        }

        #endregion


        #region AGoodTicketIsStarted()

        [Test]
        public void AGoodTicketIsStarted()
        {

            var payload   = Payload();
            var ticket    = TicketOf(payload);
            var decision  = Check(ticket, StartOf(ticket, EVSE: "DEGEFE21"));

            Assert.That(decision.Started, Is.True, decision.Why);

            Assert.Multiple(() => {
                Assert.That(decision.EVSE,                      Is.EqualTo(EVSE1), "the EVSE is not named as the station names it");
                Assert.That(decision.IdToken,                   Is.EqualTo(Convert.ToHexString(payload.Id).ToLowerInvariant()));
                Assert.That(decision.IdToken,                   Has.Length.EqualTo(32));
                Assert.That(decision.IdTag,                     Is.EqualTo(decision.IdToken![..20]));
                Assert.That(decision.Limits,                    Is.EqualTo(new StationTicketLimits(22, 120, 40)));
                Assert.That(decision.StartRequest!.Challenge,   Is.EqualTo(challenge));
                Assert.That(decision.Now,                       Is.EqualTo(Now));
                Assert.That(CBORValue.Parse(decision.ToAnswer()).AsMap().Single().Value.AsBoolean(), Is.True);
            });

        }

        #endregion

        #region ATicketOfTheCompositeIsStarted()

        [Test]
        public void ATicketOfTheCompositeIsStarted()
        {

            var composite  = MakeIssuer(COSEAlgorithm.MLDsa44Ed25519, new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var key        = MakeTicketKey(COSEAlgorithm.MLDsa44Ed25519);

            station.Issuers[EMSP] = [ composite.Held ];

            var ticket     = TicketOf(Payload(Key: key), Key: key, SignedBy: composite);
            var decision   = Check(ticket, StartOf(ticket, SignedBy: key));

            Assert.That(decision.Started, Is.True, decision.Why);

            // Signed by the other key of a composite, it is refused.
            var forged     = TicketOf(Payload(Key: key), Key: key, SignedBy: composite, ForgedIssuer: CompositeMLDsaPrivateKeyParameters.Generate(CompositeMLDsaParameters.MLDsa44Ed25519, random));
            IsRefused(Check(forged, StartOf(forged, SignedBy: key)), TicketRefusal.BadSignature, "signed by another composite key under the issuer's kid");

        }

        #endregion

        #region TheLimitsAreNarrowedAndNotRefused()

        [Test]
        public void TheLimitsAreNarrowedAndNotRefused()
        {

            station.Limits[EMSP] = new StationTicketLimits(KW: 11, KWh: 20);

            var ticket    = TicketOf(Payload(MaxKW: 22, MaxMinutes: 120, MaxKWh: 40));
            var decision  = Check(ticket, StartOf(ticket));

            Assert.That(decision.Started, Is.True, decision.Why);
            Assert.That(decision.Limits,  Is.EqualTo(new StationTicketLimits(11, 120, 20)));

            // A limit of the operator alone is taken; one of the ticket alone is kept.
            var onlyMinutes = TicketOf(Payload(MaxKW: null, MaxMinutes: 60, MaxKWh: null));
            decision = Check(onlyMinutes, StartOf(onlyMinutes));

            Assert.That(decision.Started, Is.True, decision.Why);
            Assert.That(decision.Limits,  Is.EqualTo(new StationTicketLimits(11, 60, 20)));

        }

        #endregion

        #region ATicketWithoutLimitsOfEnergyOrTimeIsRefused()

        [Test]
        public void ATicketWithoutLimitsOfEnergyOrTimeIsRefused()
        {

            station.Limits[EMSP] = new StationTicketLimits(Minutes: 60, KWh: 20);

            var ticket = TicketOf(Payload(MaxKW: 22, MaxMinutes: null, MaxKWh: null));

            IsRefused(Check(ticket, StartOf(ticket)), TicketRefusal.NoLimits, "a ticket of power alone, though the operator has limits");

        }

        #endregion

        #region TheChallengeHasToBeTheOneJustGiven()

        [Test]
        public void TheChallengeHasToBeTheOneJustGiven()
        {

            var ticket = TicketOf(Payload());

            IsRefused(Check(ticket, StartOf(ticket, Challenge: RandomNumberGenerator.GetBytes(16))), TicketRefusal.BadChallenge, "another challenge");
            IsRefused(OfflineTicketCheck.Check(ticket, StartOf(ticket), null, station, Now),       TicketRefusal.BadChallenge, "no challenge given");

        }

        #endregion

        #region AStartRequestHasToBeOfVersion2ForThisTicketAndEVSE()

        [Test]
        public void AStartRequestHasToBeOfVersion2ForThisTicketAndEVSE()
        {

            var ticket  = TicketOf(Payload());
            var other   = TicketOf(Payload());

            IsRefused(Check(ticket, StartOf(ticket, Version: 1)),           TicketRefusal.BadStartRequest, "a start request of version 1");
            IsRefused(Check(ticket, StartOf(other)),                        TicketRefusal.BadStartRequest, "a start request for another ticket");
            IsRefused(Check(ticket, StartOf(ticket, EVSE: "DE*GEF*E9*1")),  TicketRefusal.BadStartRequest, "an EVSE not of this station");
            IsRefused(Check(ticket, StartOf(ticket, SignedBy: MakeTicketKey(COSEAlgorithm.ES256))), TicketRefusal.BadSignature, "a start request not by the ticket's key");

        }

        #endregion

        #region WithoutAStatusListThatIsNotOverNothing()

        [Test]
        public void WithoutAStatusListThatIsNotOverNothing()
        {

            var ticket = TicketOf(Payload());

            IsRefused(Check(ticket, StartOf(ticket), ListIat.AddDays(1)),  TicketRefusal.NoStatusList, "a list over at its exp");

            station.Lists.Clear();
            IsRefused(Check(ticket, StartOf(ticket)),                      TicketRefusal.NoStatusList, "no list at all");

        }

        #endregion

        #region AClockBehindTheListIsTakenAsTheListsIat()

        [Test]
        public void AClockBehindTheListIsTakenAsTheListsIat()
        {

            var ticket    = TicketOf(Payload());
            var decision  = Check(ticket, StartOf(ticket), ListIat.AddDays(-30));

            Assert.That(decision.Started, Is.True, decision.Why);
            Assert.That(decision.Now,     Is.EqualTo(ListIat), "a clock that went back made the list young");

        }

        #endregion

        #region OneTicketOneCharge()

        [Test]
        public void OneTicketOneCharge()
        {

            var payload  = Payload();
            var ticket   = TicketOf(payload);

            Assert.That(Check(ticket, StartOf(ticket)).Started, Is.True);

            station.Started.Add(payload.IdText);
            IsRefused(Check(ticket, StartOf(ticket)), TicketRefusal.AlreadyUsed, "started on before");

            station.Lists[EMSP] = ListOf(payload.Id);
            IsRefused(Check(ticket, StartOf(ticket)), TicketRefusal.Revoked, "taken back");

        }

        #endregion

        #region ATicketIsGoodFromItsNbfUntilItsExp()

        [Test]
        public void ATicketIsGoodFromItsNbfUntilItsExp()
        {

            var later    = TicketOf(Payload(NotBefore: Now.AddHours(1), NotAfter: Now.AddDays(1)));
            var over     = TicketOf(Payload(NotBefore: ListIat,         NotAfter: Now));

            IsRefused(Check(later, StartOf(later)), TicketRefusal.NotValidNow, "not good yet");
            IsRefused(Check(over,  StartOf(over)),  TicketRefusal.NotValidNow, "over at its exp");

        }

        #endregion

        #region ItsConditionsHoldAtThisEVSE()

        [Test]
        public void ItsConditionsHoldAtThisEVSE()
        {

            var dc       = TicketOf(Payload(Conditions: new TicketConditions(Current: TicketCurrent.DC)));
            var here     = TicketOf(Payload(Conditions: new TicketConditions(Current: TicketCurrent.AC, Countries: [ "DE" ], CPOs: [ "DE*GEF" ], EVSEs: [ EVSE1 ])));
            var abroad   = TicketOf(Payload(Conditions: new TicketConditions(Countries: [ "AT" ])));

            IsRefused(Check(dc,     StartOf(dc)),     TicketRefusal.ConditionNotMet, "DC alone at an AC EVSE");
            IsRefused(Check(abroad, StartOf(abroad)), TicketRefusal.ConditionNotMet, "Austria alone in Germany");

            Assert.That(Check(here, StartOf(here)).Started, Is.True);

        }

        #endregion

        #region SignedByAnIssuerTheStationHoldsWhoseCertificateIsNotOver()

        [Test]
        public void SignedByAnIssuerTheStationHoldsWhoseCertificateIsNotOver()
        {

            var byOther   = TicketOf(Payload(), SignedBy: otherIssuer);
            IsRefused(Check(byOther, StartOf(byOther)), TicketRefusal.UnknownIssuer, "an issuer not held");

            var expired   = MakeIssuer(COSEAlgorithm.ES256, Now.AddHours(-1));
            station.Issuers[EMSP] = [ expired.Held ];
            var byExpired = TicketOf(Payload(), SignedBy: expired);
            IsRefused(Check(byExpired, StartOf(byExpired)), TicketRefusal.UnknownIssuer, "an issuer whose certificate is over");

            station.Issuers[EMSP] = [ issuer.Held ];
            var forged    = TicketOf(Payload(), ForgedIssuer: otherIssuer.PrivateKey);
            IsRefused(Check(forged, StartOf(forged)), TicketRefusal.BadSignature, "signed by another key under the issuer's kid");

            var once      = TicketOf(Payload(), IssuerSigns: false);
            IsRefused(Check(once, StartOf(once)), TicketRefusal.BadSignature, "signed by its own key alone");

            // Its own signature by another key than the one in it.
            var payload   = Payload();
            var notItsOwn = TicketOf(payload, Key: MakeTicketKey(COSEAlgorithm.ES256));
            IsRefused(Check(notItsOwn, StartOf(notItsOwn)), TicketRefusal.BadSignature, "its own signature not by its key");

        }

        #endregion

        #region AStatusListIsTakenWhenLaterAndSignedByAnIssuerHeld()

        [Test]
        public void AStatusListIsTakenWhenLaterAndSignedByAnIssuerHeld()
        {

            var first   = ListOf();
            var later   = first with { IssuedAt = ListIat.AddHours(1), NotAfter = ListIat.AddDays(1).AddHours(1) };
            var held    = new[] { issuer.Held };

            Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(first, issuer), EMSP, held, null,  Now, out var list, out var error), Is.True, error);
            Assert.That(list!.IssuedAt, Is.EqualTo(ListIat));

            Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(later, issuer), EMSP, held, list, Now, out var newer, out error),     Is.True, error);
            Assert.That(newer!.IssuedAt, Is.EqualTo(ListIat.AddHours(1)));

            Assert.Multiple(() => {

                Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(first, issuer),      EMSP,     held, newer, Now, out _, out _), Is.False, "an older list replaced a later one");
                Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(later, issuer),      EMSP,     held, newer, Now, out _, out _), Is.False, "a list of the same iat replaced the one held");
                Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(first, otherIssuer), EMSP,     held, null,  Now, out _, out _), Is.False, "a list signed by an issuer not held");
                Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(first, issuer),      "DE*XYZ", held, null,  Now, out _, out _), Is.False, "a list given as another EMSP's");

                var expired = MakeIssuer(COSEAlgorithm.ES256, Now.AddHours(-1));
                Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(first, expired),     EMSP,     [ expired.Held ], null, Now, out _, out _), Is.False, "a list of an issuer whose certificate is over");

            });

            // A list taken back a ticket of: what is checked next.
            var ticketOf = Payload();
            var revoking = later with { IssuedAt = ListIat.AddHours(2), Revoked = [ ticketOf.Id ] };
            Assert.That(OfflineTicketCheck.TryAcceptStatusList(SignedList(revoking, issuer), EMSP, held, newer, Now, out var taken, out error), Is.True, error);

            station.Lists[EMSP] = taken!;
            var ticket = TicketOf(ticketOf);
            IsRefused(Check(ticket, StartOf(ticket)), TicketRefusal.Revoked, "taken back by the list taken");

        }

        #endregion

        #region AnIssuerIsBelievedWhereKidAlgorithmAndCertificateAgree()

        [Test]
        public void AnIssuerIsBelievedWhereKidAlgorithmAndCertificateAgree()
        {

            Assert.Multiple(() => {
                Assert.That(TicketIssuerCertificate.TryParse("ES256",             issuer.KeyIdHex.ToLowerInvariant(), issuer.PEM, out var read, out var error), Is.True, error);
                Assert.That(read!.NotAfter,                                                                                     Is.EqualTo(new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero)));
                Assert.That(TicketIssuerCertificate.TryParse("ES256",             otherIssuer.KeyIdHex,               issuer.PEM, out _, out _), Is.False, "a kid that is not the SHA-256 of the certificate");
                Assert.That(TicketIssuerCertificate.TryParse("ML-DSA-44-Ed25519", issuer.KeyIdHex,                    issuer.PEM, out _, out _), Is.False, "an algorithm not the one of the key");
                Assert.That(TicketIssuerCertificate.TryParse("RS256",             issuer.KeyIdHex,                    issuer.PEM, out _, out _), Is.False, "an algorithm not known");
                Assert.That(TicketIssuerCertificate.TryParse("ES256",             issuer.KeyIdHex,                    "no PEM",   out _, out _), Is.False, "no PEM");
            });

        }

        #endregion

        #region AStartRequestOfVersion1IsReadAsBefore()

        [Test]
        public void AStartRequestOfVersion1IsReadAsBefore()
        {

            var ticket   = TicketOf(Payload());
            var first    = StartOf(ticket, Version: 1);
            var second   = StartOf(ticket);

            Assert.Multiple(() => {

                Assert.That(TicketRequest.TryParse(first,  TicketRequest.StartType, out var request, out var error), Is.True, error);
                Assert.That(request!.RequestVersion, Is.EqualTo(1));
                Assert.That(request.Challenge,       Is.Null);

                Assert.That(TicketRequest.TryParse(second, TicketRequest.StartType, out _, out error),                                 Is.False, "version 2 read as version 1");
                Assert.That(error,                                                                                                     Does.Contain("version 1"));

                Assert.That(TicketRequest.TryParse(second, TicketRequest.StartType, TicketRequest.OfflineVersion, out request, out error), Is.True, error);
                Assert.That(request!.Challenge,      Is.EqualTo(challenge));

                Assert.That(TicketRequest.TryParse(first,  TicketRequest.StartType, TicketRequest.OfflineVersion, out _, out _),           Is.False, "version 1 read as version 2");

            });

        }

        #endregion

    }

}
