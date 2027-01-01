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

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.protocols.WWCP.ChargingTickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.ChargingTickets
{

    /// <summary>
    /// The test vectors of the ticket format, as the whitepaper
    /// ChargingTickets gives them and the browser writes them: written here
    /// byte for byte the same, and read back as they were. And the
    /// conditions of a ticket: one this EMSP does not know refused, version 1
    /// without any, and where a ticket is held to them.
    /// </summary>
    public class TicketVectorTests
    {

        #region Data

        /// <summary>The public key of RFC 6979, A.2.5, on P-256 - a test key known to everyone.</summary>
        private const String KeyHex   = "A401022001215820" +
                                        "60FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB6" +
                                        "225820" +
                                        "7903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299";

        private const String Plain       = "A761760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73706644452A474446";
        private const String Limits      = "A861760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73706644452A474446666C696D697473A2636B576814676D696E757465731878";
        private const String Conditions  = "A961760262696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A40102200121582060FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB62258207903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299636E62661A6B36EC80637479706E4368617267696E675469636B657464656D73706644452A474446666C696D697473A3626B57F949C0636B576814676D696E7574657318786A636F6E646974696F6E73A46463706F73816644452A474546656576736573826B44452A4745462A45322A316B44452A4745462A45322A326763757272656E7462414369636F756E747269657382624445624154";

        private static readonly DateTimeOffset NotBefore  = new (2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset NotAfter   = new (2027, 1, 8, 0, 0, 0, TimeSpan.Zero);

        #endregion


        #region (private) Ticket(...)

        private static ChargingTicket Ticket(Decimal?           MaxKW       = null,
                                             UInt32?            MaxMinutes  = null,
                                             Decimal?           MaxKWh      = null,
                                             TicketConditions?  Conditions  = null)

            => new (Id:          Enumerable.Range(0, 16).Select(at => (Byte) at).ToArray(),
                    EMSP:        "DE*GDF",
                    Key:         COSEKey.Parse(Convert.FromHexString(KeyHex)),
                    NotBefore:   NotBefore,
                    NotAfter:    NotAfter,
                    MaxKW:       MaxKW,
                    MaxMinutes:  MaxMinutes,
                    MaxKWh:      MaxKWh,
                    Conditions:  Conditions,
                    Version:     2);

        private static readonly TicketConditions Held = new (Current:    TicketCurrent.AC,
                                                             Countries:  [ "DE", "AT" ],
                                                             CPOs:       [ "DE*GEF" ],
                                                             EVSEs:      [ "DE*GEF*E2*1", "DE*GEF*E2*2" ]);

        #endregion


        #region TheVectorsAreWrittenByteForByte()

        [Test]
        public void TheVectorsAreWrittenByteForByte()
        {
            Assert.Multiple(() => {
                Assert.That(Convert.ToHexString(Ticket().Encode()),                                                          Is.EqualTo(Plain),      "plain");
                Assert.That(Convert.ToHexString(Ticket(MaxMinutes: 120, MaxKWh: 20).Encode()),                               Is.EqualTo(Limits),     "limits");
                Assert.That(Convert.ToHexString(Ticket(MaxKW: 11.5m, MaxMinutes: 120, MaxKWh: 20, Conditions: Held).Encode()), Is.EqualTo(Conditions), "conditions");
            });
        }

        #endregion

        #region TheVectorsHashAsThePaperSays()

        [Test]
        public void TheVectorsHashAsThePaperSays()
        {
            Assert.Multiple(() => {
                Assert.That(Convert.ToHexString(SHA256.HashData(Convert.FromHexString(Plain))),       Is.EqualTo("8C43BA2F9C03CB50A45592A4869AE7CB7B64B915355E2AF7A3FB05B965E85AD0"));
                Assert.That(Convert.ToHexString(SHA256.HashData(Convert.FromHexString(Limits))),      Is.EqualTo("535775F9B99883666FA05F1071AE815CF180F791EF2AC954FB1A10BA0F109042"));
                Assert.That(Convert.ToHexString(SHA256.HashData(Convert.FromHexString(Conditions))),  Is.EqualTo("6FDC61CCC027A0AC7B81078C55E9B7033D9A753D0998594B66FDCC02F41CDED7"));
            });
        }

        #endregion

        #region TheVectorsAreReadAsTheyWere()

        [Test]
        public void TheVectorsAreReadAsTheyWere()
        {

            Assert.That(ChargingTicket.TryDecode(Convert.FromHexString(Conditions), out var ticket, out var error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(ticket!.Version,                Is.EqualTo(2));
                Assert.That(ticket.EMSP,                    Is.EqualTo("DE*GDF"));
                Assert.That(ticket.NotBefore,               Is.EqualTo(NotBefore));
                Assert.That(ticket.NotAfter,                Is.EqualTo(NotAfter));
                Assert.That(ticket.MaxKW,                   Is.EqualTo(11.5m));
                Assert.That(ticket.MaxMinutes,              Is.EqualTo(120));
                Assert.That(ticket.MaxKWh,                  Is.EqualTo(20m));
                Assert.That(ticket.Conditions!.Current,     Is.EqualTo(TicketCurrent.AC));
                Assert.That(ticket.Conditions.Countries,    Is.EqualTo(new[] { "DE", "AT" }));
                Assert.That(ticket.Conditions.CPOs,         Is.EqualTo(new[] { "DE*GEF" }));
                Assert.That(ticket.Conditions.EVSEs,        Is.EqualTo(new[] { "DE*GEF*E2*1", "DE*GEF*E2*2" }));
                Assert.That(Convert.ToHexString(ticket.Encode()), Is.EqualTo(Conditions), "written otherwise here");
            });

            Assert.That(ChargingTicket.TryDecode(Convert.FromHexString(Plain), out var plain, out error), Is.True, error);
            Assert.That(plain!.Conditions, Is.Null);

        }

        #endregion

        #region TheCompositeVectorOfVersion3IsWrittenAndRead()

        /// <summary>
        /// The fourth vector of the paper: the third, in version 3, its key
        /// the composite of ML-DSA-44 and Ed25519 whose private key is 64
        /// zero bytes - known to everyone, as the P-256 key of the others.
        /// </summary>
        [Test]
        public void TheCompositeVectorOfVersion3IsWrittenAndRead()
        {

            var key      = COSEKey.From(CompositeMLDsaPrivateKeyParameters.FromEncoding(CompositeMLDsaParameters.MLDsa44Ed25519, new Byte[64])).ToPublicCOSEKey();

            var payload  = new ChargingTicket(Id:          Enumerable.Range(0, 16).Select(at => (Byte) at).ToArray(),
                                              EMSP:        "DE*GDF",
                                              Key:         key,
                                              NotBefore:   NotBefore,
                                              NotAfter:    NotAfter,
                                              MaxKW:       11.5m,
                                              MaxMinutes:  120,
                                              MaxKWh:      20,
                                              Conditions:  Held,
                                              Version:     3).Encode();

            var hex      = Convert.ToHexString(payload);

            Assert.Multiple(() => {
                Assert.That(Convert.ToHexString(SHA256.HashData(key.Pub!)),  Is.EqualTo("B930F85DD9BE4A043A2886286E6DEC21CBDD88F8E9D9AA57075F2B7C8C08AD32"), "another public key");
                Assert.That(payload,                                         Has.Length.EqualTo(1544));
                Assert.That(hex,                                             Does.StartWith("A961760362696450000102030405060708090A0B0C0D0E0F636578701A6B402700636B6579A3010703383920590540" + Convert.ToHexString(key.Pub!)));
                Assert.That(hex,                                             Does.EndWith(Conditions[Conditions.IndexOf("636E6266", StringComparison.Ordinal)..]));
                Assert.That(Convert.ToHexString(SHA256.HashData(payload)),   Is.EqualTo("421C802B2D93F9D47388BC15648F350CD2490BEC0FD54FD892410030369B64D3"));
            });

            Assert.That(ChargingTicket.TryDecode(payload, out var ticket, out var error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(ticket!.Version,                       Is.EqualTo(3));
                Assert.That(TicketAlgorithms.OfCOSEKey(ticket.Key), Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(Convert.ToHexString(ticket.Encode()),  Is.EqualTo(hex), "written otherwise here");
            });

            var asVersion2 = Convert.FromHexString("A9617602" + hex[8..]);

            Assert.That(ChargingTicket.TryDecode(asVersion2, out _, out error), Is.False, "a composite key in version 2");

        }

        #endregion

        #region AFirstVersionHasNoConditions()

        [Test]
        public void AFirstVersionHasNoConditions()
        {

            // "v": 2 as the second entry of the map, made 1.
            var first = Convert.FromHexString("A9617601" + Conditions[8..]);

            Assert.That(ChargingTicket.TryDecode(first, out _, out var error), Is.False, "a version 1 with conditions was read");
            Assert.That(error, Does.Contain("conditions"));

            var plainFirst = Convert.FromHexString("A7617601" + Plain[8..]);

            Assert.That(ChargingTicket.TryDecode(plainFirst, out var ticket, out error), Is.True, error);
            Assert.That(ticket!.Version, Is.EqualTo(1));
            Assert.That(Convert.ToHexString(ticket.Encode()), Is.EqualTo(Convert.ToHexString(plainFirst)), "a version 1 was written as another");

            Assert.Throws<InvalidOperationException>(() => (ticket with { Conditions = Held }).Encode());

        }

        #endregion

        #region AConditionNotKnownIsRefused()

        [Test]
        public void AConditionNotKnownIsRefused()
        {

            var known    = CBORValue.FromMap([ new ("current", "AC") ]);
            var unknown  = CBORValue.FromMap([ new ("current", "AC"), new ("colour", "green") ]);
            var empty    = CBORValue.FromMap([ ]);
            var nothing  = CBORValue.FromMap([ new ("countries", CBORValue.FromArray([ ])) ]);

            Assert.Multiple(() => {
                Assert.That(TicketConditions.TryReadCBOR(known,   out _, out var error), Is.True,  error);
                Assert.That(TicketConditions.TryReadCBOR(unknown, out _, out error),     Is.False, "a condition not known was read");
                Assert.That(error,                                                         Does.Contain("colour"));
                Assert.That(TicketConditions.TryReadCBOR(empty,   out _, out _),         Is.False, "no condition at all was read");
                Assert.That(TicketConditions.TryReadCBOR(nothing, out _, out _),         Is.False, "an empty list was read");
            });

        }

        #endregion

        #region ConditionsAreWithinThoseRequired()

        [Test]
        public void ConditionsAreWithinThoseRequired()
        {

            var required = new TicketConditions(Countries: [ "DE", "AT" ]);

            Assert.Multiple(() => {
                Assert.That(Held.WhyNotWithin(required),                                     Is.Null);
                Assert.That(new TicketConditions(Countries: [ "DE" ]).WhyNotWithin(required), Is.Null);
                Assert.That(new TicketConditions(Countries: [ "FR" ]).WhyNotWithin(required), Is.Not.Null, "a country beyond was taken");
                Assert.That(new TicketConditions(Current: TicketCurrent.AC).WhyNotWithin(required), Is.Not.Null, "no country was taken where one is required");
                Assert.That(Held.WhyNotWithin(new TicketConditions(Current: TicketCurrent.DC)), Is.Not.Null, "AC was taken where DC is required");
            });

        }

        #endregion

        #region ConditionsAreHeldWhereEveryConnectorIsOfTheirCurrent()

        [Test]
        public void ConditionsAreHeldWhereEveryConnectorIsOfTheirCurrent()
        {

            Assert.Multiple(() => {

                Assert.That(Held.WhyNotHeldAt("DE", "DE*GEF", "DE*GEF*E2*1", [ "AC_3_PHASE" ]),               Is.Null);
                Assert.That(Held.WhyNotHeldAt("AT", "DE*GEF", "DEGEFE21",     [ "AC_1_PHASE", "AC_3_PHASE" ]), Is.Null, "an EVSE written without stars was not the same");

                Assert.That(Held.WhyNotHeldAt("DE", "DE*GEF", "DE*GEF*E2*1", [ "AC_3_PHASE", "DC" ]),          Is.Not.Null, "an EVSE of AC and DC was taken for AC");
                Assert.That(Held.WhyNotHeldAt("DE", "DE*GEF", "DE*GEF*E2*1", [ ]),                             Is.Not.Null, "an EVSE whose current is not told was taken");
                Assert.That(Held.WhyNotHeldAt("FR", "DE*GEF", "DE*GEF*E2*1", [ "AC_3_PHASE" ]),               Is.Not.Null, "another country was taken");
                Assert.That(Held.WhyNotHeldAt(null, "DE*GEF", "DE*GEF*E2*1", [ "AC_3_PHASE" ]),               Is.Not.Null, "a country not told was taken");
                Assert.That(Held.WhyNotHeldAt("DE", "DE*ABC", "DE*GEF*E2*1", [ "AC_3_PHASE" ]),               Is.Not.Null, "another CPO was taken");
                Assert.That(Held.WhyNotHeldAt("DE", "DE*GEF", "DE*GEF*E2*3", [ "AC_3_PHASE" ]),               Is.Not.Null, "another EVSE was taken");

                Assert.That(new TicketConditions(Current: TicketCurrent.DC).WhyNotHeldAt("DE", "DE*GEF", "DE*GEF*E9", [ "DC", "DC" ]), Is.Null);

            });

        }

        #endregion

    }

}
