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

using cloud.charging.open.protocols.WWCP.ChargingTickets;

#endregion

namespace cloud.charging.open.protocols.WWCP.UnitTests.ChargingTickets
{

    /// <summary>
    /// The status list of an EMSP's charging tickets as a station reads it:
    /// the fifth test vector of the whitepaper ChargingTickets written byte
    /// for byte and read back, and a payload that is not what a list says
    /// refused.
    /// </summary>
    [TestFixture]
    public class TicketStatusListTests
    {

        #region Data

        /// <summary>
        /// The fifth test vector of the paper: the status list of DE*GDF,
        /// signed 2027-01-01T00:00:00Z, believed for a day, two tickets taken
        /// back - the ids 00..0F and 0F..00.
        /// </summary>
        private const String  StatusVector        = "A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B65648250000102030405060708090A0B0C0D0E0F500F0E0D0C0B0A09080706050403020100";
        private const String  StatusVectorSHA256  = "377E93274BEFFAA3656655797EA09B8060D8E8CA42E3668F41BF5BF5F8E507CE";

        #endregion


        #region AStatusListPayloadIsRefusedFor(Hex)

        [TestCase("A6617602636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656480",                              "another version")]
        [TestCase("A6617601636578701A6B36EC80636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656480",                              "over when it was signed")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B6564814F000102030405060708090A0B0C0D0E", "an id of 15 bytes")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B65648250000102030405060708090A0B0C0D0E0F50000102030405060708090A0B0C0D0E0F", "an id twice")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656482500F0E0D0C0B0A0908070605040302010050000102030405060708090A0B0C0D0E0F", "ids not sorted")]
        public void AStatusListPayloadIsRefusedFor(String Hex, String What)
        {
            Assert.That(TicketStatusList.TryDecode(Convert.FromHexString(Hex), out _, out var error), Is.False, What);
            Assert.That(error, Is.Not.Null.And.Not.Empty, What);
        }

        #endregion

        #region TheStatusVectorIsWrittenAndRead()

        [Test]
        public void TheStatusVectorIsWrittenAndRead()
        {

            var list = new TicketStatusList("DE*GDF",
                                            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                                            new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero),
                                            [ Enumerable.Range(0, 16).Select(at => (Byte) (15 - at)).ToArray(),
                                              Enumerable.Range(0, 16).Select(at => (Byte) at).ToArray() ]);

            Assert.Multiple(() => {
                Assert.That(Convert.ToHexString(list.Encode()),                                   Is.EqualTo(StatusVector), "the ids not sorted, or written otherwise");
                Assert.That(Convert.ToHexString(SHA256.HashData(Convert.FromHexString(StatusVector))), Is.EqualTo(StatusVectorSHA256));
                Assert.That(TicketStatusList.TryDecode(Convert.FromHexString(StatusVector), out var read, out var error), Is.True, error);
                Assert.That(read!.Revoked,                                                        Has.Count.EqualTo(2));
                Assert.That(Convert.ToHexString(read.Encode()),                                   Is.EqualTo(StatusVector));
            });

        }

        #endregion

    }

}
