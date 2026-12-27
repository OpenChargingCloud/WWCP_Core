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

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using Newtonsoft.Json.Linq;

using cloud.charging.open.protocols.WWCP.WebSockets;
using org.GraphDefined.Vanaheimr.Illias;

#endregion

namespace cloud.charging.open.protocols.WWCP.NetworkingNode
{

    /// <summary>
    /// The routing of messages within the overlay network.
    /// </summary>
    /// <param name="NetworkingNode">The parent networking node.</param>
    public class Routing(INetworkingNode NetworkingNode)
    {

        #region Data

        private readonly ConcurrentDictionary<NetworkingNode_Id, List<Reachability>>  reachableNetworkingNodes = [];
        private readonly ConcurrentDictionary<NetworkingNode_Id, NetworkingNode_Id>   namesOnTheWire           = [];

        #endregion

        #region Properties

        /// <summary>
        /// The parent networking node.
        /// </summary>
        public INetworkingNode NetworkingNode { get; } = NetworkingNode;

        #endregion



        /// <summary>
        /// All clients the routing table uses, over whatever transport.
        /// </summary>
        public IEnumerable<IWWCPClient> AllClients
            => reachableNetworkingNodes.Values.
                   SelectMany(fff => fff).
                   Select    (rrr => rrr.Client).
                   Where     (www => www is not null).
                   Cast<IWWCPClient>();

        /// <summary>
        /// All servers the routing table uses, over whatever transport.
        /// </summary>
        public IEnumerable<IWWCPServer> AllServers
            => reachableNetworkingNodes.Values.
                   SelectMany(fff => fff).
                   Select    (rrr => rrr.Server).
                   Where     (www => www is not null).
                   Cast<IWWCPServer>();

        /// <summary>
        /// All HTTP WebSocket clients the routing table uses.
        /// </summary>
        public IEnumerable<IWWCPWebSocketClient> AllWebSocketClients
            => AllClients.OfType<IWWCPWebSocketClient>();

        /// <summary>
        /// All HTTP WebSocket servers the routing table uses.
        /// </summary>
        public IEnumerable<IWWCPWebSocketServer> AllWebSocketServers
            => AllServers.OfType<IWWCPWebSocketServer>();


        public IEnumerable<NetworkRoutingInformation> GetNetworkRoutingInformation()
        {

            var xx = reachableNetworkingNodes.
                   SelectMany(kvp => kvp.Value).
                   Select    (reachability => new NetworkRoutingInformation(
                                                  reachability.DestinationId,
                                                  new VirtualNetworkLinkInformation(
                                                      Distance:     1,
                                                      Capacity:     null,
                                                      Latency:      null,
                                                      PacketLoss:   null,
                                                      CustomData:   null
                                                  ),
                                                  new VirtualNetworkLinkInformation(
                                                      Distance:     1,
                                                      Capacity:     null,
                                                      Latency:      null,
                                                      PacketLoss:   null,
                                                      CustomData:   null
                                                  ),
                                                  reachability.Priority,
                                                  reachability.Weight,
                                                  null
                                                  //reachability.NetworkingHub,
                                                  //reachability.Timestamp,
                                                  //reachability.Timeout
                                              )).
                   ToArray();

            return xx;

        }


        #region LookupNetworkingNode (DestinationId, out Reachability)

        public Boolean LookupNetworkingNode(NetworkingNode_Id                      DestinationId,
                                            [NotNullWhen(true)] out Reachability?  Reachability)
        {

            if (reachableNetworkingNodes.TryGetValue(DestinationId, out var reachabilityList) &&
                reachabilityList is not null &&
                reachabilityList.Count > 0)
            {

                var reachabilityGroup  = reachabilityList.
                                             GroupBy(entry => entry.Priority).
                                             OrderBy(group => group.Key).
                                             First  ();

                var reachability       = reachabilityGroup.First();

                if (reachabilityGroup.Count() > 1)
                {

                    var shuffledGroup     = reachabilityGroup.OrderBy(_ => UUIDv7.Generate()).ToArray();
                    var totalWeight       = reachabilityGroup.Sum(reachability => reachability.Weight);
                    var randomNumber      = new Random().Next(0, totalWeight);

                    // Without any weight none of them is preferred.
                    reachability = totalWeight == 0
                                       ? shuffledGroup.First()
                                       : shuffledGroup.First(r => {
                                             randomNumber -= r.Weight;
                                             return randomNumber < 0;
                                         });

                }


                if (reachability.NetworkingHub.HasValue)
                {

                    var visitedIds = new HashSet<NetworkingNode_Id>();

                    do
                    {

                        if (reachability.NetworkingHub.HasValue)
                        {

                            visitedIds.Add(reachability.NetworkingHub.Value);

                            if (reachableNetworkingNodes.TryGetValue(reachability.NetworkingHub.Value, out var reachability2List) &&
                                reachability2List is not null &&
                                reachability2List.Count > 0)
                            {
                                reachability = reachability2List.OrderBy(entry => entry.Priority).First();
                            }

                            // Loop detected!
                            if (reachability.NetworkingHub.HasValue && visitedIds.Contains(reachability.NetworkingHub.Value))
                                break;

                        }

                    } while (reachability.Client is null &&
                             reachability.Server is null);

                }

                Reachability = reachability;
                return true;

            }

            Reachability = null;
            return false;

        }

        #endregion


        #region AddOrUpdateStaticRouting     (DestinationId,  WebSocketClient,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public List<Reachability>

            AddOrUpdateStaticRouting(NetworkingNode_Id     DestinationId,
                                     IWWCPClient           WebSocketClient,
                                     Byte?                 Priority    = 0,
                                     Byte?                 Weight      = 1,
                                     DateTimeOffset?       Timestamp   = null,
                                     DateTimeOffset?       Timeout     = null)


            => reachableNetworkingNodes.AddOrUpdate(

                   DestinationId,

                   (id)                   => [
                                                 Reachability.FromWebSocketClient(
                                                     DestinationId,
                                                     WebSocketClient,
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     Priority,
                                                     Weight,
                                                     Timeout: Timeout
                                                 )
                                             ],

                   (id, reachabilityList) => {

                       var reachability = Reachability.FromWebSocketClient(
                                              DestinationId,
                                              WebSocketClient,
                                              new VirtualNetworkLinkInformation(Distance: 1),
                                              new VirtualNetworkLinkInformation(Distance: 1),
                                              Priority,
                                              Weight,
                                              Timeout: Timeout
                                          );

                       if (reachabilityList is null)
                           return [ reachability ];

                       else
                       {

                           // For thread-safety!
                           var updatedReachabilityList = new List<Reachability>();
                           updatedReachabilityList.AddRange(reachabilityList.Where(entry => entry.Priority != reachability.Priority));
                           updatedReachabilityList.Add     (reachability);

                           return updatedReachabilityList;

                       }

                   }

               );

        #endregion

        #region AddOrUpdateStaticRouting     (DestinationIds, WebSocketClient,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public void AddOrUpdateStaticRouting(IEnumerable<NetworkingNode_Id>  DestinationIds,
                                             IWWCPClient                     WebSocketClient,
                                             Byte?                           Priority    = 0,
                                             Byte?                           Weight      = 1,
                                             DateTimeOffset?                 Timestamp   = null,
                                             DateTimeOffset?                 Timeout     = null)
        {

            foreach (var destinationId in DestinationIds)
                AddOrUpdateStaticRouting(
                    destinationId,
                    WebSocketClient,
                    Priority,
                    Weight,
                    Timestamp,
                    Timeout
                );

        }

        #endregion


        #region AddOrUpdateStaticRouting     (DestinationId,  WebSocketServer,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public List<Reachability>

            AddOrUpdateStaticRouting(NetworkingNode_Id     DestinationId,
                                     IWWCPServer           WebSocketServer,
                                     Byte?                 Priority    = 0,
                                     Byte?                 Weight      = 1,
                                     DateTimeOffset?       Timestamp   = null,
                                     DateTimeOffset?       Timeout     = null)


            => reachableNetworkingNodes.AddOrUpdate(

                   DestinationId,

                   (id)                   => [
                                                 Reachability.FromWebSocketServer(
                                                     DestinationId,
                                                     WebSocketServer,
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     Priority,
                                                     Weight,
                                                     Timeout: Timeout
                                                 )
                                             ],

                   (id, reachabilityList) => {

                       var reachability = Reachability.FromWebSocketServer(
                                              DestinationId,
                                              WebSocketServer,
                                              new VirtualNetworkLinkInformation(Distance: 1),
                                              new VirtualNetworkLinkInformation(Distance: 1),
                                              Priority,
                                              Weight,
                                              Timeout: Timeout
                                          );

                       if (reachabilityList is null)
                           return [reachability];

                       else
                       {

                           // For thread-safety!
                           var updatedReachabilityList = new List<Reachability>();
                           updatedReachabilityList.AddRange(reachabilityList.Where(entry => entry.Priority != reachability.Priority));
                           updatedReachabilityList.Add(reachability);

                           return updatedReachabilityList;

                       }

                   }

               );

        #endregion

        #region AddOrUpdateStaticRouting     (DestinationIds, WebSocketClient,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public void AddOrUpdateStaticRouting(IEnumerable<NetworkingNode_Id>  DestinationIds,
                                             IWWCPServer                     WebSocketServer,
                                             Byte?                           Priority    = 0,
                                             Byte?                           Weight      = 1,
                                             DateTimeOffset?                 Timestamp   = null,
                                             DateTimeOffset?                 Timeout     = null)
        {

            foreach (var destinationId in DestinationIds)
                AddOrUpdateStaticRouting(
                    destinationId,
                    WebSocketServer,
                    Priority,
                    Weight,
                    Timestamp,
                    Timeout
                );

        }

        #endregion


        #region AddOrUpdateStaticRouting     (DestinationId,  NetworkingHubId,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public List<Reachability>

            AddOrUpdateStaticRouting(NetworkingNode_Id  DestinationId,
                                     NetworkingNode_Id  NetworkingHubId,
                                     Byte?              Priority    = 0,
                                     Byte?              Weight      = 1,
                                     DateTimeOffset?    Timestamp   = null,
                                     DateTimeOffset?    Timeout     = null)


            => reachableNetworkingNodes.AddOrUpdate(

                   DestinationId,

                   (id)                   => [
                                                 Reachability.FromNetworkingHub(
                                                     DestinationId,
                                                     NetworkingHubId,
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     new VirtualNetworkLinkInformation(Distance: 1),
                                                     Priority,
                                                     Weight,
                                                     Timeout: Timeout
                                                 )
                                             ],

                   (id, reachabilityList) => {

                       var l = reachabilityList.AddAndReturnList(
                           Reachability.FromNetworkingHub(
                               DestinationId,
                               NetworkingHubId,
                               new VirtualNetworkLinkInformation(Distance: 1),
                               new VirtualNetworkLinkInformation(Distance: 1),
                               Priority,
                               Weight,
                               Timeout: Timeout
                           )
                       );

                       return l;

                       //var reachability = Reachability.FromNetworkingHub(
                       //                       DestinationId,
                       //                       NetworkingHubId,
                       //                       new VirtualNetworkLinkInformation(Distance: 1),
                       //                       new VirtualNetworkLinkInformation(Distance: 1),
                       //                       Priority,
                       //                       Weight,
                       //                       Timeout: Timeout
                       //                   );

                       //if (reachabilityList is null)
                       //    return [ reachability ];

                       //else
                       //{

                       //    // For thread-safety!
                       //    var updatedReachabilityList = new List<Reachability>();
                       //    updatedReachabilityList.AddRange(reachabilityList.Where(entry => entry.Priority != reachability.Priority));
                       //    updatedReachabilityList.Add     (reachability);

                       //    return updatedReachabilityList;

                       //}

                   }

               );

        #endregion

        #region AddOrUpdateStaticRouting     (DestinationIds, NetworkingHubId,        Priority = 0, Weight = 1, Timestamp = null, Timeout = null)

        public void AddOrUpdateStaticRouting(IEnumerable<NetworkingNode_Id>  DestinationIds,
                                             NetworkingNode_Id               NetworkingHubId,
                                             Byte?                           Priority    = 0,
                                             Byte?                           Weight      = 1,
                                             DateTimeOffset?                 Timestamp   = null,
                                             DateTimeOffset?                 Timeout     = null)
        {

            foreach (var destinationId in DestinationIds)
                AddOrUpdateStaticRouting(
                    destinationId,
                    NetworkingHubId,
                    Priority,
                    Weight,
                    Timestamp,
                    Timeout
                );

        }

        #endregion


        #region RemoveStaticRouting          (DestinationId,  NetworkingHubId = null, Priority = 0)

        /// <summary>
        /// Take away the routes to the given destination: all of them, or only
        /// those through the given networking hub.
        /// </summary>
        /// <param name="DestinationId">The destination.</param>
        /// <param name="NetworkingHubId">The networking hub the routes lead through, or null for every route to the destination, whatever its priority.</param>
        /// <param name="Priority">The priority of the routes through the networking hub, or null for any.</param>
        public void RemoveStaticRouting(NetworkingNode_Id   DestinationId,
                                        NetworkingNode_Id?  NetworkingHubId   = null,
                                        Byte?               Priority          = 0)
        {

            if (!NetworkingHubId.HasValue)
            {
                reachableNetworkingNodes.TryRemove(DestinationId, out _);
                return;
            }

            while (reachableNetworkingNodes.TryGetValue(DestinationId, out var reachabilityList))
            {

                // For thread-safety: replaced only where nobody changed it meanwhile.
                var remaining = reachabilityList.Where(entry => entry.NetworkingHub != NetworkingHubId ||
                                                                (Priority.HasValue && entry.Priority != Priority)).ToList();

                if (remaining.Count == reachabilityList.Count)
                    break;

                if (remaining.Count > 0
                        ? reachableNetworkingNodes.TryUpdate(DestinationId, remaining, reachabilityList)
                        : reachableNetworkingNodes.TryRemove(new KeyValuePair<NetworkingNode_Id, List<Reachability>>(DestinationId, reachabilityList)))
                    break;

            }

            //csmsChannel.Item1.RemoveStaticRouting(DestinationId,
            //                                      NetworkingHubId);

        }

        #endregion

        #region RemoveStaticRouting          (Client)

        /// <summary>
        /// Take away every route that leads through the given client, whatever its
        /// destination: the client's connection has ended.
        /// </summary>
        /// <remarks>
        /// Only the routes of this client. Another connection to the same
        /// destination, through another client or a server, keeps its route.
        /// </remarks>
        /// <param name="Client">The client whose connection has ended.</param>
        public void RemoveStaticRouting(IWWCPClient Client)
        {

            foreach (var destinationId in reachableNetworkingNodes.Keys)
            {

                while (reachableNetworkingNodes.TryGetValue(destinationId, out var reachabilityList) &&
                       reachabilityList is not null &&
                       reachabilityList.Any(reachability => ReferenceEquals(reachability.Client, Client)))
                {

                    // For thread-safety: replaced only where nobody changed it meanwhile.
                    var remaining = reachabilityList.Where(reachability => !ReferenceEquals(reachability.Client, Client)).ToList();

                    if (remaining.Count > 0
                            ? reachableNetworkingNodes.TryUpdate(destinationId, remaining, reachabilityList)
                            : reachableNetworkingNodes.TryRemove(new KeyValuePair<NetworkingNode_Id, List<Reachability>>(destinationId, reachabilityList)))
                        break;

                }

            }

        }

        #endregion



        #region SetNameOnTheWire(RouteName, NameOnTheWire) / OnTheWire(Destination)

        /// <summary>
        /// Say what the node at the end of a route is called in what is sent to
        /// it, where the route is known by a name of this node's own: a line to
        /// a back end, known as "connection-" and the id of its connection, so
        /// that two lines of one version are two routes.
        /// </summary>
        /// <remarks>
        /// In the overlay network a frame carries where it goes, and the node
        /// at the other end reads it: a name of this node's own it does not
        /// know, and takes what is sent to it for something to pass on. The
        /// route still decides the line; the frame names what that line's far
        /// end answers to. In the plain frame of OCPP nothing of it is sent.
        /// </remarks>
        /// <param name="RouteName">The name of the route, this node's own.</param>
        /// <param name="NameOnTheWire">What the node at its end answers to.</param>
        public void SetNameOnTheWire(NetworkingNode_Id  RouteName,
                                     NetworkingNode_Id  NameOnTheWire)
        {

            if (RouteName == NameOnTheWire)
                namesOnTheWire.TryRemove(RouteName, out _);

            else
                namesOnTheWire[RouteName] = NameOnTheWire;

        }

        /// <summary>
        /// Where a message goes as it is written on the line: its first hop by
        /// the name the node at the end of its route answers to, where the
        /// route has a name of this node's own - see SetNameOnTheWire.
        /// </summary>
        /// <param name="Destination">Where the message goes, as routed.</param>
        public SourceRouting OnTheWire(SourceRouting Destination)

            => Destination.IsNotNullOrEmpty &&
               namesOnTheWire.TryGetValue(Destination.Next, out var nameOnTheWire)
                   ? SourceRouting.To([ nameOnTheWire, .. Destination.Skip(1) ])
                   : Destination;

        #endregion


        public JArray ToJSON()
        {

            var json = new JArray(
                           reachableNetworkingNodes.
                               OrderBy(kvp   => kvp.Key).
                               GroupBy(kvp   => kvp.Key).
                               Select (group => new JArray(
                                                    group.Key.ToString(),
                                                    new JArray(group.SelectMany(kvpList => new JArray(kvpList.Value.Select(reachability => reachability.ToJSON(IgnoreDestinationId: true)))))
                                                ))
                       );

            return json;

        }


    }

}
