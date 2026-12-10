// ... (rest of the file remains the same)

## Real-Time Map Hub

SignalR hubs push vehicle and asset positions to map clients (Leaflet) without polling. Two hubs are mapped in `Program.cs`:

| Hub | Endpoint | Purpose |
|-----|----------|---------|
| `LocationHub` | `/hubs/location` | Live positions, vehicle status, alerts, fleet status |
| `RoutePlaybackHub` | `/hubs/playback` | Route playback progress for a single route |

Both hubs require API key authentication (`ApiKeyAuthenticationOptions.DefaultScheme`).

### Connecting

```javascript
const connection = new signalR.HubConnectionBuilder()
    .withUrl("https://localhost:5001/hubs/location", {
        headers: { "X-API-Key": "<client-api-key>" }
    })
    .withAutomaticReconnect()
    .build();

await connection.start();
await connection.invoke("SubscribeToFleet", "north");
await connection.invoke("RequestAllVehicleLocations");
```

### Subscriptions

Subscriptions are SignalR groups managed by the hub:

- `SubscribeToVehicle(int vehicleId)` / `UnsubscribeFromVehicle(int vehicleId)` - group `vehicle-{id}`
- `SubscribeToVehicles(int[] ids)` - bulk version of the above
- `SubscribeToFleet(string fleetName)` / `UnsubscribeFromFleet(string fleetName)` - group `fleet-{name}`

### Client-to-server methods

| Method | Behaviour |
|--------|-----------|
| `SendLocationUpdate(CreateLocationDto)` | Records a location, then buffers it through `LocationUpdateThrottler` (per asset type). Requires role `device` or `ingest`. |
| `RequestAllVehicleLocations()` | Replies to the caller with `PositionSnapshot`. Use on reconnect to resync markers. |
| `RequestVehicleLocation(int vehicleId)` | Replies with `VehicleLocation`. |
| `RequestOnlineVehicleCount()` | Replies with `OnlineVehicleCount`. |
| `NotifyAssetRemoved(int vehicleId)` | Broadcasts `AssetRemoved` and clears throttler state. Requires role `device` or `ingest`. |
| `BroadcastVehicleStatusChange(int vehicleId, string newStatus)` | Broadcasts `VehicleStatusChanged`. Requires role `device` or `ingest`. |
| `BroadcastRouteProgress(int routeId, int completionPercentage, string status)` | Broadcasts `RouteProgressUpdated` to the group of the vehicle assigned to the route. |
| `SendAlert(int vehicleId, string alertType, string message)` | Broadcasts `Alert`. Requires role `device` or `ingest`. |
| `BroadcastFleetStatus(string fleetName, int onlineCount, int totalCount)` | Broadcasts `FleetStatusUpdated` to the fleet group. |
| `NotifyVehicleStaleAsync(...)` / `NotifyVehicleActiveAsync(...)` | Broadcast `VehicleStale` / `VehicleActive` events. Require role `device` or `ingest`. |
| `Ping()` | Replies with `Pong`. |

Errors are reported to the caller as an `Error` message with a short text, not as a thrown exception.

### Server-to-client events

`ReceiveLocationUpdate`, `PositionSnapshot`, `VehicleLocation`, `VehicleStatusChanged`, `AssetRemoved`, `RouteProgressUpdated`, `Alert`, `FleetStatusUpdated`, `VehicleStale`, `VehicleActive`, `GeofenceAlert`, `Error`.

### Server-side broadcasting

Application code should not use `IHubContext` directly. Use `MapHubService` (`src/SignalRMapRealtime/Hubs/MapHubService.cs`), which wraps the `LocationHub` context and exposes methods such as `BroadcastLocationAsync(group, location)`, `SendGeofenceAlertAsync(connectionId, alert)` and `BroadcastVehicleStatusAsync(vehicleId, status)`.

### Configuration

- `SignalRHubs:MaxConnectionsPerHub` in `SignalrMapRealtimeOptions` (range 100-50000, default 10000).
- `LocationThrottle` section (`ThrottleOptions`) controls per-asset-type throttling and coalescing of incoming location updates.

## VehicleController

`VehicleController` is an API controller that manages vehicle data, providing endpoints for CRUD operations on vehicles with status tracking. Vehicles represent entities being tracked on the map (cars, trucks, couriers, etc.). The controller supports pagination, filtering by status, and returns vehicle data in a standardized API response format.

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new vehicle
        var newVehicle = new CreateVehicleDto
        {
            RegistrationNumber = "ABC123",
            Name = "Test Vehicle"
        };

        var createResponse = await client.PostAsJsonAsync("api/Vehicle", newVehicle);
        var createdVehicle = await createResponse.Content.ReadFromJsonAsync<ApiResponse<VehicleDto>>();
        Console.WriteLine($"Created vehicle: {createdVehicle?.Data?.Id}");

        // Get all vehicles
        var getAllResponse = await client.GetAsync("api/Vehicle?pageNumber=1&pageSize=10");
        var allVehicles = await getAllResponse.Content.ReadFromJsonAsync<ApiResponse<PaginatedResponse<VehicleDto>>>();
        Console.WriteLine($"Total vehicles: {allVehicles?.Data?.TotalCount}");

        // Get a specific vehicle by ID
        var getByIdResponse = await client.GetAsync($"api/Vehicle/{createdVehicle?.Data?.Id}");
        var singleVehicle = await getByIdResponse.Content.ReadFromJsonAsync<ApiResponse<VehicleDto>>();
        Console.WriteLine($"Vehicle: {singleVehicle?.Data?.Name}");

        // Update a vehicle
        var updateVehicle = new UpdateVehicleDto
        {
            Name = "Updated Test Vehicle"
        };
        var updateResponse = await client.PutAsJsonAsync($"api/Vehicle/{createdVehicle?.Data?.Id}", updateVehicle);
        var updatedVehicle = await updateResponse.Content.ReadFromJsonAsync<ApiResponse<VehicleDto>>();
        Console.WriteLine($"Updated vehicle: {updatedVehicle?.Data?.Name}");

        // Delete a vehicle
        var deleteResponse = await client.DeleteAsync($"api/Vehicle/{createdVehicle?.Data?.Id}");
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");

        // Get vehicle status
        var statusResponse = await client.GetAsync($"api/Vehicle/{createdVehicle?.Data?.Id}/status");
        var vehicleStatus = await statusResponse.Content.ReadFromJsonAsync<ApiResponse<object>>();
        Console.WriteLine($"Vehicle status: {vehicleStatus?.Data}");
    }
}
```

## AssetController

`AssetController` is an API controller that manages asset tracking data, providing endpoints for CRUD operations on assets with status tracking. Assets represent trackable items like packages, equipment, or parcels that can be monitored on the map. The controller supports pagination, returns asset data in a standardized API response format, and includes proper error handling and logging.

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new asset
        var newAsset = new AssetDto
        {
            Name = "Package #12345",
            AssetType = "Package",
            Condition = "New"
        };

        var createResponse = await client.PostAsJsonAsync("api/Asset", newAsset);
        var createdAsset = await createResponse.Content.ReadFromJsonAsync<ApiResponse<AssetDto>>();
        Console.WriteLine($"Created asset: {createdAsset?.Data?.Id}");

        // Get all assets with pagination
        var getAllResponse = await client.GetAsync("api/Asset?pageNumber=1&pageSize=20");
        var allAssets = await getAllResponse.Content.ReadFromJsonAsync<ApiResponse<PaginatedResponse<AssetDto>>>();
        Console.WriteLine($"Total assets: {allAssets?.Data?.TotalCount}");

        // Get a specific asset by ID
        var getByIdResponse = await client.GetAsync($"api/Asset/{createdAsset?.Data?.Id}");
        var singleAsset = await getByIdResponse.Content.ReadFromJsonAsync<ApiResponse<AssetDto>>();
        Console.WriteLine($"Asset: {singleAsset?.Data?.Name}");

        // Update an asset
        var updateAsset = new AssetDto
        {
            Name = "Package #12345 - Updated",
            AssetType = "Package",
            Condition = "Good"
        };
        var updateResponse = await client.PutAsJsonAsync($"api/Asset/{createdAsset?.Data?.Id}", updateAsset);
        var updatedAsset = await updateResponse.Content.ReadFromJsonAsync<ApiResponse<AssetDto>>();
        Console.WriteLine($"Updated asset: {updatedAsset?.Data?.Name}");

        // Delete an asset
        var deleteResponse = await client.DeleteAsync($"api/Asset/{createdAsset?.Data?.Id}");
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");
    }
}
```

## GeofenceController

`GeofenceController` is an API controller that manages geofence zones and evaluates vehicle positions against configured boundaries. It provides endpoints for retrieving active zones, registering new zones, removing existing zones, and checking vehicle locations against geofence boundaries to generate boundary-crossing alerts. The controller supports circle and polygon zone shapes and emits alerts only on state changes (entry/exit events).

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Get all active geofence zones
        var getZonesResponse = await client.GetAsync("api/Geofence");
        var zones = await getZonesResponse.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<GeofenceDto>>>();
        Console.WriteLine($"Active zones: {zones?.Data?.Count}");

        // Register a new circular geofence zone
        var newZone = new CreateGeofenceDto
        {
            Name = "Warehouse District",
            ShapeType = GeofenceShapeType.Circle,
            Coordinates = new[] { -73.9857, 40.7484 },
            RadiusMeters = 500,
            Description = "Restricted area around warehouse"
        };

        var registerResponse = await client.PostAsJsonAsync("api/Geofence", newZone);
        var registeredZone = await registerResponse.Content.ReadFromJsonAsync<ApiResponse<GeofenceDto>>();
        Console.WriteLine($"Registered zone: {registeredZone?.Data?.Id}");

        // Check vehicle location against geofences
        var vehicleId = Guid.NewGuid();
        var checkResponse = await client.PostAsJsonAsync(
            $"api/Geofence/check?vehicleId={vehicleId}&latitude=40.7484&longitude=-73.9857",
            (object)null);
        var alerts = await checkResponse.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<GeofenceAlertDto>>>();
        Console.WriteLine($"Geofence alerts: {alerts?.Data?.Count}");

        // Remove the zone
        var deleteResponse = await client.DeleteAsync($"api/Geofence/{registeredZone?.Data?.Id}");
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");
    }
}
```

## GeofenceDtoExtensions
`GeofenceDtoExtensions` provides extension methods for `GeofenceDto` to facilitate common geofence operations including point-in-zone testing, polygon parsing, distance calculations, and geofence type identification. These methods simplify working with both circular and polygonal geofence zones.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.DTOs;

class Program
{
    static void Main()
    {
        // Create a circular geofence (500m radius around a warehouse)
        var circleGeofence = new GeofenceDto
        {
            Id = Guid.NewGuid(),
            Name = "Warehouse Zone",
            Type = nameof(GeofenceType.Circle),
            CenterLatitude = 40.7484,
            CenterLongitude = -73.9857,
            RadiusKm = 0.5, // 500 meters
            PolygonCoordinates = null
        };

        // Test if a point is inside the circular geofence
        bool isInsideCircle = circleGeofence.ContainsPoint(40.7484, -73.9857);
        Console.WriteLine($"Point inside circle: {isInsideCircle}"); // True

        // Calculate distance from center to a point
        double? distance = circleGeofence.DistanceTo(40.7485, -73.9858);
        Console.WriteLine($"Distance from center: {distance:F3} km");

        // Check if it's a circle geofence
        bool isCircle = circleGeofence.IsCircle();
        Console.WriteLine($"Is circle geofence: {isCircle}"); // True

        // Check if it's a polygon geofence
        bool isPolygon = circleGeofence.IsPolygon();
        Console.WriteLine($"Is polygon geofence: {isPolygon}"); // False

        // Create a polygonal geofence (warehouse perimeter)
        var polygonGeofence = new GeofenceDto
        {
            Id = Guid.NewGuid(),
            Name = "Warehouse Perimeter",
            Type = nameof(GeofenceType.Polygon),
            CenterLatitude = null,
            CenterLongitude = null,
            RadiusKm = null,
            PolygonCoordinates = "40.7480,-73.9860;40.7480,-73.9850;40.7490,-73.9850;40.7490,-73.9860"
        };

        // Get polygon points
        var polygonPoints = polygonGeofence.GetPolygonPoints();
        Console.WriteLine($"Polygon has {polygonPoints.Count} points");

        // Test if a point is inside the polygonal geofence
        bool isInsidePolygon = polygonGeofence.ContainsPoint(40.7485, -73.9855);
        Console.WriteLine($"Point inside polygon: {isInsidePolygon}");
    }
}
```

## GeoJsonSerializer

`GeoJsonSerializer` converts location data, routes, and geofences to GeoJSON format, a standardized geographic data format used by mapping libraries like Leaflet and Mapbox. It provides static methods to serialize single locations, collections of locations, routes, and geofence circles into valid GeoJSON strings with proper coordinate ordering and camelCase property naming.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.Formatters;

class Program
{
    static void Main()
    {
        // Serialize a single location to GeoJSON Point feature
        var location = new Location
        {
            Id = Guid.NewGuid(),
            VehicleId = Guid.NewGuid(),
            Latitude = 40.7128,
            Longitude = -74.0060,
            Accuracy = 5.2,
            Altitude = 10.5,
            LocationType = "GPS"
        };
        
        string locationJson = GeoJsonSerializer.SerializeLocation(location);
        Console.WriteLine(locationJson);
        
        // Serialize multiple locations to GeoJSON FeatureCollection
        var locations = new List<Location>();
        for (int i = 0; i < 5; i++)
        {
            locations.Add(new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7128 + (i * 0.001),
                Longitude = -74.0060 + (i * 0.001),
                Accuracy = 5.0,
                Altitude = 10.0,
                LocationType = "GPS"
            });
        }
        
        string locationsJson = GeoJsonSerializer.SerializeLocations(locations);
        Console.WriteLine(locationsJson);
        
        // Serialize a route to GeoJSON LineString feature
        var route = new Route
        {
            Id = Guid.NewGuid(),
            Name = "Downtown to Warehouse",
            Description = "Delivery route",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        
        var waypoints = new List<(double Latitude, double Longitude)>
        {
            (40.7128, -74.0060),      // Start: Manhattan
            (40.7484, -73.9857),      // Mid: Brooklyn Bridge
            (40.7580, -73.9855)       // End: Downtown Brooklyn
        };
        
        string routeJson = GeoJsonSerializer.SerializeRoute(route, waypoints);
        Console.WriteLine(routeJson);
        
        // Serialize a geofence circle to GeoJSON
        string geofenceJson = GeoJsonSerializer.SerializeGeofence(
            Guid.NewGuid(),
            40.7484,
            -73.9857,
            500.0
        );
        Console.WriteLine(geofenceJson);
    }
}
```

## GeofenceAlertsClient

`GeofenceAlertsClient` is a SignalR client that connects to a real-time location tracking hub to receive and process geofence alerts for vehicles. It monitors vehicle movements against configured geofence zones and handles various alert types including geofence entry/exit, speed violations, and communication loss. The client can be used to track vehicle movements in restricted areas and trigger appropriate responses.

### Usage Example

```csharp
using System;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples;

class Program
{
    static async Task Main()
    {
        // Create a geofence alerts client for a specific vehicle
        var hubUrl = "https://localhost:5001/locationHub";
        var vehicleId = Guid.NewGuid().ToString();
        var client = new GeofenceAlertsClient(hubUrl, vehicleId);

        // Connect to the SignalR hub
        await client.Connect();

        // Add geofence zones to monitor
        client.AddGeofence("Warehouse District", 40.7128, -74.0060, 1.0);
        client.AddGeofence("Office Park", 40.7489, -73.9680, 0.5);
        client.AddGeofence("Restricted Zone Alpha", 40.7614, -73.9776, 2.0);

        Console.WriteLine("Listening for geofence alerts... Press Enter to exit");
        Console.ReadLine();

        // Disconnect when done
        await client.Disconnect();
    }
}
```

### Complete Usage with Alert Handling

```csharp
using System;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples;

class Program
{
    static async Task Main()
    {
        // Create client with custom hub URL
        var client = new GeofenceAlertsClient(
            "https://api.example.com/locationHub",
            "TRUCK-999-FLEET"
        );

        // Connect to the hub
        await client.Connect();

        // Configure geofence zones
        client.AddGeofence("Warehouse", 40.7128, -74.0060, 1.0);
        client.AddGeofence("Loading Dock", 40.7484, -73.9857, 0.5);
        client.AddGeofence("Security Perimeter", 40.7580, -73.9855, 1.5);

        Console.WriteLine("=== Geofence Monitoring Started ===");
        Console.WriteLine("Waiting for alerts... (press Enter to stop)");
        
        // Keep running to receive alerts
        Console.ReadLine();

        // Clean up
        await client.Disconnect();
        Console.WriteLine("Monitoring stopped.");
    }
}
```

## RouteOptimizationClient

`RouteOptimizationClient` is a helper class for creating, optimizing, and managing delivery routes with multiple waypoints. It provides functionality to calculate distances between locations, optimize waypoint order using nearest-neighbor algorithm, simulate route execution, and interact with a route management API. The client is useful for logistics applications that need to plan efficient delivery routes.

### Usage Example

```csharp
using System;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples;

class Program
{
static async Task Main()
{
// Create a route optimization client
var client = new RouteOptimizationClient(
"https://localhost:5001",
"your-api-key-here"
);

// Run the route optimization example with a vehicle
var vehicleId = Guid.NewGuid().ToString();
await client.RunExample(vehicleId);
}
}
```

### Complete Usage Example with Custom Waypoints

```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples;

class Program
{
static async Task Main()
{
// Create a route optimization client
var client = new RouteOptimizationClient(
"https://api.example.com",
"sk-1234567890abcdef"
);

// Create custom waypoints for a delivery route
var waypoints = new List<Waypoint>
{
new Waypoint { Order = 1, Latitude = 40.7128, Longitude = -74.0060, Name = "Warehouse - Start" },
new Waypoint { Order = 2, Latitude = 40.7489, Longitude = -73.9680, Name = "Customer A" },
new Waypoint { Order = 3, Latitude = 40.7614, Longitude = -73.9776, Name = "Customer B" },
new Waypoint { Order = 4, Latitude = 40.7282, Longitude = -73.7949, Name = "Customer C" },
new Waypoint { Order = 5, Latitude = 40.6892, Longitude = -74.0445, Name = "Warehouse - End" }
};

// Optimize the waypoint order
var optimizedWaypoints = client.OptimizeWaypointOrder(waypoints);

Console.WriteLine("Optimized Route Order:");
foreach (var wp in optimizedWaypoints)
{
Console.WriteLine($" {wp.Order}. {wp.Name} ({wp.Latitude:F4}, {wp.Longitude:F4})");
}

// Run the example
var vehicleId = Guid.NewGuid().ToString();
await client.RunExample(vehicleId);
}
}
```

## PlaybackController

`PlaybackController` provides REST endpoints for managing historical route playback sessions, retrieving timelines, snapshots, and statistics. It enables clients to start a playback session, query active sessions, obtain the state of a specific session, stop a session, and fetch detailed timeline or snapshot data for a tracking session.

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Start a playback session
        var startRequest = new StartPlaybackRequest
        {
            SessionId = 1,
            SpeedMultiplier = 1.0
        };
        var startResponse = await client.PostAsJsonAsync("api/Playback/sessions", startRequest);
        var startResult = await startResponse.Content.ReadFromJsonAsync<ApiResponse<object>>();
        var playbackId = startResult?.Data?.PlaybackId;
        Console.WriteLine($"Started playback: {playbackId}");

        // Get all active sessions
        var sessionsResponse = await client.GetAsync("api/Playback/sessions");
        var sessions = await sessionsResponse.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<PlaybackSessionDto>>>();
        Console.WriteLine($"Active sessions: {sessions?.Data?.Count}");

        // Get state of the started session
        var stateResponse = await client.GetAsync($"api/Playback/sessions/{playbackId}");
        var state = await stateResponse.Content.ReadFromJsonAsync<ApiResponse<PlaybackSessionDto>>();
        Console.WriteLine($"Session state: {state?.Data?.Status}");

        // Get timeline for a tracking session
        var timelineResponse = await client.GetAsync("api/Playback/timeline/1");
        var timeline = await timelineResponse.Content.ReadFromJsonAsync<ApiResponse<RouteTimelineDto>>();
        Console.WriteLine($"Timeline points: {timeline?.Data?.Points?.Count}");

        // Get a snapshot at a specific time
        var snapshotResponse = await client.GetAsync($"api/Playback/snapshot/1?timestamp={DateTime.UtcNow:o}");
        var snapshot = await snapshotResponse.Content.ReadFromJsonAsync<ApiResponse<PlaybackFrameDto>>();
        Console.WriteLine($"Snapshot vehicle: {snapshot?.Data?.Vehicle?.Id}");

        // Get statistics for the session
        var statsResponse = await client.GetAsync("api/Playback/statistics/1");
        var stats = await statsResponse.Content.ReadFromJsonAsync<ApiResponse<PlaybackStatisticsDto>>();
        Console.WriteLine($"Total distance: {stats?.Data?.TotalDistanceKm} km");

        // Stop the playback session
        var stopResponse = await client.DeleteAsync($"api/Playback/sessions/{playbackId}");
        Console.WriteLine($"Stop status: {stopResponse.StatusCode}");
    }
}
```

## AssetControllerTests

`AssetControllerTests` contains integration tests for the `AssetController` API controller, which manages CRUD operations for assets in the SignalRMapRealtime application. The test class verifies that the controller endpoints correctly handle creating, reading, updating, and deleting assets, including proper status codes, content types, and error handling. Tests cover scenarios like invalid model validation, non-existent resource lookups, and ID mismatch scenarios.

## AssetControllerTestsValidation

`AssetControllerTestsValidation` provides validation helpers for `AssetControllerTests` and related asset DTOs (`AssetDto`, `CreateAssetDto`, `UpdateAssetDto`). It offers extension methods to validate asset instances, check validity, and ensure valid state with detailed error messages. The validation methods return lists of human-readable error messages, making it easy to provide user feedback when invalid data is encountered.

### Usage Example

```csharp
using System;
using System.Linq;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.IntegrationTests;

class Program
{
    static void Main()
    {
        // Validate an AssetDto instance
        var validAsset = new AssetDto
        {
            Name = "Medical Equipment #XYZ-789",
            AssetType = AssetType.Equipment,
            Status = "Available",
            Value = 1500.00m,
            SerialNumber = "MED-XYZ-789-001"
        };

        var validationErrors = validAsset.Validate();
        Console.WriteLine($"Valid AssetDto has {validationErrors.Count} errors"); // 0

        // Validate an invalid AssetDto instance
        var invalidAsset = new AssetDto
        {
            Name = "", // Empty name
            AssetType = AssetType.Equipment,
            Value = -100.00m // Negative value
        };

        var invalidErrors = invalidAsset.Validate();
        Console.WriteLine($"Invalid AssetDto has {invalidErrors.Count} errors:");
        foreach (var error in invalidErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output:
        // - Asset name is required and cannot be empty or whitespace.
        // - Asset value cannot be negative.

        // Check if an AssetDto is valid
        bool isValid = invalidAsset.IsValid();
        Console.WriteLine($"Is invalid AssetDto valid? {isValid}"); // False

        // Ensure a valid AssetDto (throws if invalid)
        try
        {
            validAsset.EnsureValid();
            Console.WriteLine("Valid AssetDto passed EnsureValid successfully");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"ERROR: {ex.Message}");
        }

        // Validate a CreateAssetDto instance
        var createAsset = new CreateAssetDto
        {
            Name = "New Equipment",
            SerialNumber = "NEW-001",
            AssetType = AssetType.Equipment,
            Value = 2500.00m
        };

        var createErrors = createAsset.Validate();
        Console.WriteLine($"CreateAssetDto validation errors: {createErrors.Count}"); // 0

        // Validate an UpdateAssetDto instance
        var updateAsset = new UpdateAssetDto
        {
            Name = "Updated Equipment Name",
            Value = 2750.00m
        };

        var updateErrors = updateAsset.Validate();
        Console.WriteLine($"UpdateAssetDto validation errors: {updateErrors.Count}"); // 0
    }
}
```

## BulkLocationImporterExtensions
`BulkLocationImporterExtensions` provides extension methods for `BulkLocationImporter` that simplify working with bulk location data imports from CSV files. These methods offer validation, statistics gathering, and filtered import capabilities without requiring direct file manipulation. The extensions support single and multiple file imports, date filtering, and comprehensive statistics collection including vehicle counts, geographic bounds, and speed metrics.

### Usage Example

```csharp
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.IntegrationTests;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new asset using the test helper
        var newAsset = AssetControllerTestsExtensions.CreateTestAssetDto(
            name: "Medical Equipment #XYZ-789",
            type: AssetType.Equipment,
            status: "Available"
        );

        // Create asset via API
        var createResponse = await client.PostAsJsonAsync("api/Asset", newAsset);
        var createdAsset = await createResponse.ShouldBeCreatedResource<AssetDto>();
        Console.WriteLine($"Created asset: {createdAsset.Id} - {createdAsset.Name}");

        // Get all assets with pagination
        var getAllResponse = await client.GetAsync("api/Asset?pageNumber=1&pageSize=20");
        var allAssets = await getAllResponse.ShouldReturnAssetList();
        Console.WriteLine($"Total assets: {allAssets.Count}");

        // Get a specific asset by ID
        var getByIdResponse = await client.GetAsync($"api/Asset/{createdAsset.Id}");
        var singleAsset = await getByIdResponse.ShouldReturnAsset(createdAsset.Id);
        Console.WriteLine($"Asset: {singleAsset.Name} (Status: {singleAsset.Status})");

        // Update an asset
        var updateAsset = AssetControllerTestsExtensions.CreateTestAssetDto(
            id: createdAsset.Id,
            name: "Medical Equipment #XYZ-789 - Updated",
            type: AssetType.Equipment,
            status: "InUse"
        );
        var updateResponse = await client.PutAsJsonAsync($"api/Asset/{createdAsset.Id}", updateAsset);
        await updateResponse.ShouldBeSuccessfulJsonResponse();
        Console.WriteLine($"Update status: {updateResponse.StatusCode}");

        // Delete an asset
        var deleteResponse = await client.DeleteAsync($"api/Asset/{createdAsset.Id}");
        await deleteResponse.ShouldIndicateSuccessfulDeletion();
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");

        // Test not found scenario
        var notFoundResponse = await client.GetAsync($"api/Asset/99999");
        await notFoundResponse.ShouldBeNotFound();

        // Test bad request scenario
        var badRequestResponse = await client.PostAsJsonAsync("api/Asset", new { });
        await badRequestResponse.ShouldBeBadRequest();
    }
}
```

## LocationControllerTests

`LocationControllerTests` contains integration tests for the `LocationController` API controller, which manages CRUD operations for location data in the SignalRMapRealtime application. The test class verifies that the controller endpoints correctly handle creating, reading, updating, and deleting locations, including proper status codes, content types, and error handling. Tests cover scenarios like invalid model validation, non-existent resource lookups, and ID mismatch scenarios.

### Usage Example

```csharp
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Newtonsoft.Json;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;
using Xunit;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new location
        var newLocation = new LocationDto
        {
            Latitude = 40.7128,
            Longitude = -74.0060,
            Timestamp = DateTime.UtcNow,
            Accuracy = 5.2,
            Speed = 45.5,
            Heading = 90
        };

        var createResponse = await client.PostAsync("/api/Location",
            new StringContent(JsonConvert.SerializeObject(newLocation), Encoding.UTF8, "application/json"));
        var createdLocation = await createResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Created location response status: {createResponse.StatusCode}");

        // Get all locations with pagination
        var getAllResponse = await client.GetAsync("/api/Location?pageNumber=1&pageSize=20");
        var allLocations = await getAllResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get all locations response status: {getAllResponse.StatusCode}");

        // Get a specific location by ID
        var locationId = JsonConvert.DeserializeObject<LocationDto>(createdLocation)?.Id ?? Guid.Empty;
        var getByIdResponse = await client.GetAsync($"/api/Location/{locationId}");
        var singleLocation = await getByIdResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get location by ID response status: {getByIdResponse.StatusCode}");

        // Update a location
        var updateLocation = new LocationDto
        {
            Id = locationId,
            Latitude = 40.7484,
            Longitude = -73.9857,
            Timestamp = DateTime.UtcNow.AddMinutes(1),
            Accuracy = 6.1,
            Speed = 55.0,
            Heading = 180
        };
        var updateResponse = await client.PutAsync($"/api/Location/{locationId}",
            new StringContent(JsonConvert.SerializeObject(updateLocation), Encoding.UTF8, "application/json"));
        Console.WriteLine($"Update location response status: {updateResponse.StatusCode}");

        // Delete a location
        var deleteResponse = await client.DeleteAsync($"/api/Location/{locationId}");
        Console.WriteLine($"Delete location response status: {deleteResponse.StatusCode}");
    }
}
```

## LocationControllerTestsValidation

`LocationControllerTestsValidation` provides validation helpers for `LocationControllerTests` and related location DTOs (`LocationDto`, `CreateLocationDto`, `UpdateLocationDto`). It offers extension methods to validate location instances, check validity, and ensure valid state with detailed error messages. The validation methods return lists of human-readable error messages, making it easy to provide user feedback when invalid data is encountered.

### Usage Example

```csharp
using System;
using System.Linq;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.IntegrationTests;

class Program
{
    static void Main()
    {
        // Validate a LocationDto instance
        var validLocation = new LocationDto
        {
            Latitude = 40.7128,
            Longitude = -74.0060,
            Timestamp = DateTime.UtcNow,
            Accuracy = 5.2,
            Speed = 45.5,
            Heading = 90
        };

        var validationErrors = validLocation.Validate();
        Console.WriteLine($"Valid LocationDto has {validationErrors.Count} errors"); // 0

        // Validate an invalid LocationDto instance
        var invalidLocation = new LocationDto
        {
            Latitude = 200.0, // Invalid latitude (> 90)
            Longitude = -300.0, // Invalid longitude (< -180)
            Timestamp = DateTime.MinValue, // Invalid timestamp
            Accuracy = -1.0 // Negative accuracy
        };

        var invalidErrors = invalidLocation.Validate();
        Console.WriteLine($"Invalid LocationDto has {invalidErrors.Count} errors:");
        foreach (var error in invalidErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output:
        // - Latitude must be between -90 and 90 degrees.
        // - Longitude must be between -180 and 180 degrees.
        // - Timestamp must be a valid date.
        // - Accuracy must be non-negative.

        // Check if a LocationDto is valid
        bool isValid = invalidLocation.IsValid();
        Console.WriteLine($"Is invalid LocationDto valid? {isValid}"); // False

        // Ensure a valid LocationDto (throws if invalid)
        try
        {
            validLocation.EnsureValid();
            Console.WriteLine("Valid LocationDto passed EnsureValid successfully");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"ERROR: {ex.Message}");
        }

        // Validate a CreateLocationDto instance
        var createLocation = new CreateLocationDto
        {
            Latitude = 40.7484,
            Longitude = -73.9857,
            Accuracy = 6.1,
            Speed = 55.0,
            Heading = 180
        };

        var createErrors = createLocation.Validate();
        Console.WriteLine($"CreateLocationDto validation errors: {createErrors.Count}"); // 0

        // Validate an UpdateLocationDto instance
        var updateLocation = new UpdateLocationDto
        {
            Latitude = 40.7580,
            Longitude = -73.9855,
            Accuracy = 7.2
        };

        var updateErrors = updateLocation.Validate();
        Console.WriteLine($"UpdateLocationDto validation errors: {updateErrors.Count}"); // 0
    }
}
```

## VehicleControllerTests

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new asset
        var newAsset = new AssetDto
        {
            Name = "Medical Equipment #XYZ-789",
            Type = AssetType.Equipment,
            Status = "Available"
        };

        var createResponse = await client.PostAsJsonAsync("api/Asset", newAsset);
        var createdAsset = await createResponse.Content.ReadFromJsonAsync<ApiResponse<AssetDto>>();
        Console.WriteLine($"Created asset: {createdAsset?.Data?.Id} - {createdAsset?.Data?.Name}");

        // Get all assets with pagination
        var getAllResponse = await client.GetAsync("api/Asset?pageNumber=1&pageSize=20");
        var allAssets = await getAllResponse.Content.ReadFromJsonAsync<ApiResponse<PaginatedResponse<AssetDto>>>();
        Console.WriteLine($"Total assets: {allAssets?.Data?.TotalCount}");

        // Get a specific asset by ID
        var getByIdResponse = await client.GetAsync($"api/Asset/{createdAsset?.Data?.Id}");
        var singleAsset = await getByIdResponse.Content.ReadFromJsonAsync<ApiResponse<AssetDto>>();
        Console.WriteLine($"Asset: {singleAsset?.Data?.Name} (Status: {singleAsset?.Data?.Status})");

        // Update an asset
        var updateAsset = new AssetDto
        {
            Id = createdAsset?.Data?.Id ?? Guid.Empty,
            Name = "Medical Equipment #XYZ-789 - Updated",
            Type = AssetType.Equipment,
            Status = "InUse"
        };
        var updateResponse = await client.PutAsJsonAsync($"api/Asset/{createdAsset?.Data?.Id}", updateAsset);
        Console.WriteLine($"Update status: {updateResponse.StatusCode}");

        // Delete an asset
        var deleteResponse = await client.DeleteAsync($"api/Asset/{createdAsset?.Data?.Id}");
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");
    }
}
```

## BulkLocationImporterExtensions
`BulkLocationImporterExtensions` provides extension methods for `BulkLocationImporter` that simplify working with bulk location data imports from CSV files. These methods offer validation, statistics gathering, and filtered import capabilities without requiring direct file manipulation. The extensions support single and multiple file imports, date filtering, and comprehensive statistics collection including vehicle counts, geographic bounds, and speed metrics.

### Usage Example

```csharp
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.IntegrationTests;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new asset using the test helper
        var newAsset = AssetControllerTestsExtensions.CreateTestAssetDto(
            name: "Medical Equipment #XYZ-789",
            type: AssetType.Equipment,
            status: "Available"
        );

        // Create asset via API
        var createResponse = await client.PostAsJsonAsync("api/Asset", newAsset);
        var createdAsset = await createResponse.ShouldBeCreatedResource<AssetDto>();
        Console.WriteLine($"Created asset: {createdAsset.Id} - {createdAsset.Name}");

        // Get all assets with pagination
        var getAllResponse = await client.GetAsync("api/Asset?pageNumber=1&pageSize=20");
        var allAssets = await getAllResponse.ShouldReturnAssetList();
        Console.WriteLine($"Total assets: {allAssets.Count}");

        // Get a specific asset by ID
        var getByIdResponse = await client.GetAsync($"api/Asset/{createdAsset.Id}");
        var singleAsset = await getByIdResponse.ShouldReturnAsset(createdAsset.Id);
        Console.WriteLine($"Asset: {singleAsset.Name} (Status: {singleAsset.Status})");

        // Update an asset
        var updateAsset = AssetControllerTestsExtensions.CreateTestAssetDto(
            id: createdAsset.Id,
            name: "Medical Equipment #XYZ-789 - Updated",
            type: AssetType.Equipment,
            status: "InUse"
        );
        var updateResponse = await client.PutAsJsonAsync($"api/Asset/{createdAsset.Id}", updateAsset);
        await updateResponse.ShouldBeSuccessfulJsonResponse();
        Console.WriteLine($"Update status: {updateResponse.StatusCode}");

        // Delete an asset
        var deleteResponse = await client.DeleteAsync($"api/Asset/{createdAsset.Id}");
        await deleteResponse.ShouldIndicateSuccessfulDeletion();
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");

        // Test not found scenario
        var notFoundResponse = await client.GetAsync($"api/Asset/99999");
        await notFoundResponse.ShouldBeNotFound();

        // Test bad request scenario
        var badRequestResponse = await client.PostAsJsonAsync("api/Asset", new { });
        await badRequestResponse.ShouldBeBadRequest();
    }
}
```

## WaypointTests
`WaypointTests` contains unit tests for the `Waypoint` class, which verifies the core functionality of waypoints in tracking routes. The test class validates waypoint completion logic, coordinate validation, time window handling, and state management. Tests cover scenarios like marking waypoints as completed with arrival/departure times, resetting waypoints to incomplete states, validating geographic coordinates, and checking for time window configurations.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.Domain.Models;

class Program
{
    static void Main()
    {
        // Create a new waypoint for a delivery route
        var waypoint = new Waypoint
        {
            Order = 1,
            Name = "Warehouse Pickup",
            Latitude = 40.7128,
            Longitude = -74.0060,
            Address = "123 Main St, New York, NY",
            ArrivalTimeStart = "2024-01-15T08:00:00",
            ArrivalTimeEnd = "2024-01-15T10:00:00"
        };

        // Complete the waypoint with arrival and departure times
        var arrivalTime = DateTime.Parse("2024-01-15T08:30:00");
        var departureTime = DateTime.Parse("2024-01-15T08:45:00");
        waypoint.CompleteWaypoint(arrivalTime, departureTime);

        Console.WriteLine($"Waypoint completed: {waypoint.IsCompleted}");
        Console.WriteLine($"Arrival: {waypoint.ActualArrivalTime}");
        Console.WriteLine($"Departure: {waypoint.ActualDepartureTime}");

        // Check if coordinates are valid
        bool hasValidCoords = waypoint.HasValidCoordinates();
        Console.WriteLine($"Valid coordinates: {hasValidCoords}");

        // Check if time window is configured
        bool hasTimeWindow = waypoint.HasTimeWindow();
        Console.WriteLine($"Has time window: {hasTimeWindow}");

        // Reset the waypoint to incomplete state
        waypoint.Reset();
        Console.WriteLine($"After reset - completed: {waypoint.IsCompleted}");
    }
}
```

## LocationControllerTests

`LocationControllerTests` contains integration tests for the `LocationController` API controller, which manages CRUD operations for location data in the SignalRMapRealtime application. The test class verifies that the controller endpoints correctly handle creating, reading, updating, and deleting locations, including proper status codes, content types, and error handling. Tests cover scenarios like invalid model validation, non-existent resource lookups, and ID mismatch scenarios.

### Usage Example

```csharp
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Newtonsoft.Json;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;
using Xunit;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new location
        var newLocation = new LocationDto
        {
            Latitude = 40.7128,
            Longitude = -74.0060,
            Timestamp = DateTime.UtcNow,
            Accuracy = 5.2,
            Speed = 45.5,
            Heading = 90
        };

        var createResponse = await client.PostAsync("/api/Location",
            new StringContent(JsonConvert.SerializeObject(newLocation), Encoding.UTF8, "application/json"));
        var createdLocation = await createResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Created location response status: {createResponse.StatusCode}");

        // Get all locations with pagination
        var getAllResponse = await client.GetAsync("/api/Location?pageNumber=1&pageSize=20");
        var allLocations = await getAllResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get all locations response status: {getAllResponse.StatusCode}");

        // Get a specific location by ID
        var locationId = JsonConvert.DeserializeObject<LocationDto>(createdLocation)?.Id ?? Guid.Empty;
        var getByIdResponse = await client.GetAsync($"/api/Location/{locationId}");
        var singleLocation = await getByIdResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get location by ID response status: {getByIdResponse.StatusCode}");

        // Update a location
        var updateLocation = new LocationDto
        {
            Id = locationId,
            Latitude = 40.7484,
            Longitude = -73.9857,
            Timestamp = DateTime.UtcNow.AddMinutes(1),
            Accuracy = 6.1,
            Speed = 55.0,
            Heading = 180
        };
        var updateResponse = await client.PutAsync($"/api/Location/{locationId}",
            new StringContent(JsonConvert.SerializeObject(updateLocation), Encoding.UTF8, "application/json"));
        Console.WriteLine($"Update location response status: {updateResponse.StatusCode}");

        // Delete a location
        var deleteResponse = await client.DeleteAsync($"/api/Location/{locationId}");
        Console.WriteLine($"Delete location response status: {deleteResponse.StatusCode}");
    }
}
```

## LocationControllerTestsValidation

`LocationControllerTestsValidation` provides validation helpers for `LocationControllerTests` and related location DTOs (`LocationDto`, `CreateLocationDto`, `UpdateLocationDto`). It offers extension methods to validate location instances, check validity, and ensure valid state with detailed error messages. The validation methods return lists of human-readable error messages, making it easy to provide user feedback when invalid data is encountered.

### Usage Example

```csharp
using System;
using System.Linq;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.IntegrationTests;

class Program
{
    static void Main()
    {
        // Validate a LocationDto instance
        var validLocation = new LocationDto
        {
            Latitude = 40.7128,
            Longitude = -74.0060,
            Timestamp = DateTime.UtcNow,
            Accuracy = 5.2,
            Speed = 45.5,
            Heading = 90
        };

        var validationErrors = validLocation.Validate();
        Console.WriteLine($"Valid LocationDto has {validationErrors.Count} errors"); // 0

        // Validate an invalid LocationDto instance
        var invalidLocation = new LocationDto
        {
            Latitude = 200.0, // Invalid latitude (> 90)
            Longitude = -300.0, // Invalid longitude (< -180)
            Timestamp = DateTime.MinValue, // Invalid timestamp
            Accuracy = -1.0 // Negative accuracy
        };

        var invalidErrors = invalidLocation.Validate();
        Console.WriteLine($"Invalid LocationDto has {invalidErrors.Count} errors:");
        foreach (var error in invalidErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output:
        // - Latitude must be between -90 and 90 degrees.
        // - Longitude must be between -180 and 180 degrees.
        // - Timestamp must be a valid date.
        // - Accuracy must be non-negative.

        // Check if a LocationDto is valid
        bool isValid = invalidLocation.IsValid();
        Console.WriteLine($"Is invalid LocationDto valid? {isValid}"); // False

        // Ensure a valid LocationDto (throws if invalid)
        try
        {
            validLocation.EnsureValid();
            Console.WriteLine("Valid LocationDto passed EnsureValid successfully");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"ERROR: {ex.Message}");
        }

        // Validate a CreateLocationDto instance
        var createLocation = new CreateLocationDto
        {
            Latitude = 40.7484,
            Longitude = -73.9857,
            Accuracy = 6.1,
            Speed = 55.0,
            Heading = 180
        };

        var createErrors = createLocation.Validate();
        Console.WriteLine($"CreateLocationDto validation errors: {createErrors.Count}"); // 0

        // Validate an UpdateLocationDto instance
        var updateLocation = new UpdateLocationDto
        {
            Latitude = 40.7580,
            Longitude = -73.9855,
            Accuracy = 7.2
        };

        var updateErrors = updateLocation.Validate();
        Console.WriteLine($"UpdateLocationDto validation errors: {updateErrors.Count}"); // 0
    }
}
```

## VehicleControllerTests

### Usage Example

```csharp
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Newtonsoft.Json;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;
using Xunit;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new vehicle
        var newVehicle = new VehicleDto
        {
            Make = "Toyota",
            Model = "Camry",
            Year = 2022,
            LicensePlate = "CAMRY2022",
            Status = VehicleStatus.Available
        };

        var createResponse = await client.PostAsync("/api/Vehicle", 
            new StringContent(JsonConvert.SerializeObject(newVehicle), Encoding.UTF8, "application/json"));
        var createdVehicle = await createResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Created vehicle response status: {createResponse.StatusCode}");

        // Get all vehicles
        var getAllResponse = await client.GetAsync("/api/Vehicle");
        var allVehicles = await getAllResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get all vehicles response status: {getAllResponse.StatusCode}");

        // Get a specific vehicle by ID
        var vehicleId = JsonConvert.DeserializeObject<VehicleDto>(createdVehicle)?.Id ?? Guid.Empty;
        var getByIdResponse = await client.GetAsync($"/api/Vehicle/{vehicleId}");
        var singleVehicle = await getByIdResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get vehicle by ID response status: {getByIdResponse.StatusCode}");

        // Update a vehicle
        var updateVehicle = new VehicleDto
        {
            Id = vehicleId,
            Make = "Toyota",
            Model = "Camry LE",
            Year = 2023,
            LicensePlate = "CAMRY2022",
            Status = VehicleStatus.InUse
        };
        var updateResponse = await client.PutAsync($"/api/Vehicle/{vehicleId}",
            new StringContent(JsonConvert.SerializeObject(updateVehicle), Encoding.UTF8, "application/json"));
        Console.WriteLine($"Update vehicle response status: {updateResponse.StatusCode}");

        // Delete a vehicle
        var deleteResponse = await client.DeleteAsync($"/api/Vehicle/{vehicleId}");
        Console.WriteLine($"Delete vehicle response status: {deleteResponse.StatusCode}");
    }
}
```

## DockerDeploymentExample

`DockerDeploymentExample` demonstrates how to deploy and interact with the SignalR Map Realtime API when running in Docker containers. This example shows basic API operations including health checks, vehicle management, and location tracking through the Docker-deployed service.

### Usage Example

```csharp
using System;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples.DockerDeployment;

class Program
{
    static async Task Main()
    {
        // Create a Docker deployment example instance
        // Default URL is http://localhost:5000 (adjust if using Docker network)
        var dockerExample = new DockerDeploymentExample("http://signalr-map-realtime:5000");
        
        // Run the complete Docker deployment example
        await dockerExample.RunDockerExampleAsync();
        
        Console.WriteLine("\nExample completed. Docker containers are now running the API!");
    }
}
```

## SessionAnalyticsReporter

`SessionAnalyticsReporter` analyzes and reports on tracking session statistics. It generates comprehensive analytics reports for vehicles, including distance traveled, speed metrics, duration, and other key performance indicators. The reporter can display formatted console output and export data to CSV format for further analysis.

### Usage Example

```csharp
using System;
using System.IO;
using System.Threading.Tasks;
using SignalRMapRealtime.Examples;

class Program
{
    static async Task Main()
    {
        // Create a session analytics reporter
        var reporter = new SessionAnalyticsReporter(
            baseUrl: "https://api.example.com",
            apiKey: "your-api-key-here"
        );

        // Generate analytics report for a vehicle
        var vehicleId = Guid.NewGuid().ToString();
        await reporter.GenerateVehicleAnalyticsReport(vehicleId);

        // Export analytics to CSV
        var outputPath = Path.Combine(Directory.GetCurrentDirectory(), "vehicle_analytics.csv");
        await reporter.ExportAnalyticsToCsv(vehicleId, outputPath);
        Console.WriteLine($"Analytics exported to: {outputPath}");

        // Run the complete example
        await reporter.RunExample(vehicleId);
    }
}
```

## RouteControllerTests

`RouteControllerTests` contains integration tests for the `RouteController` API controller, which manages CRUD operations for routes in the SignalRMapRealtime application. The test class verifies that the controller endpoints correctly handle creating, reading, updating, and deleting routes, including proper status codes, content types, and error handling. Tests cover scenarios like invalid model validation, non-existent resource lookups, and ID mismatch scenarios.

### Usage Example

```csharp
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Newtonsoft.Json;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Models;
using Xunit;

class Program
{
    static async Task Main()
    {
        // Example using WebApplicationFactory for integration testing
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new route
        var newRoute = new RouteDto
        {
            Name = "Downtown to Airport",
            Description = "Delivery route from downtown to airport"
        };

        var createResponse = await client.PostAsync("/api/Route",
            new StringContent(JsonConvert.SerializeObject(newRoute), Encoding.UTF8, "application/json"));
        var createdRoute = await createResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Created route response status: {createResponse.StatusCode}");

        // Get all routes with pagination
        var getAllResponse = await client.GetAsync("/api/Route?pageNumber=1&pageSize=20");
        var allRoutes = await getAllResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get all routes response status: {getAllResponse.StatusCode}");

        // Get a specific route by ID
        var routeId = JsonConvert.DeserializeObject<RouteDto>(createdRoute)?.Id ?? Guid.Empty;
        var getByIdResponse = await client.GetAsync($"/api/Route/{routeId}");
        var singleRoute = await getByIdResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"Get route by ID response status: {getByIdResponse.StatusCode}");

        // Update a route
        var updateRoute = new RouteDto
        {
            Id = routeId,
            Name = "Downtown to Airport - Updated",
            Description = "Updated delivery route description"
        };
        var updateResponse = await client.PutAsync($"/api/Route/{routeId}",
            new StringContent(JsonConvert.SerializeObject(updateRoute), Encoding.UTF8, "application/json"));
        Console.WriteLine($"Update route response status: {updateResponse.StatusCode}");

        // Delete a route
        var deleteResponse = await client.DeleteAsync($"/api/Route/{routeId}");
        Console.WriteLine($"Delete route response status: {deleteResponse.StatusCode}");
    }
}
```

## VehicleDtoExtensions

`VehicleDtoExtensions` provides extension methods for `VehicleDto` to facilitate common vehicle operations including online status checking, status comparisons, status string formatting, location details extraction, basic information formatting, and attention requirement determination. These methods simplify working with vehicle data and provide convenient utility functions for vehicle management.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Domain.Enums;

class Program
{
    static void Main()
    {
        // Create a sample vehicle
        var vehicle = new VehicleDto
        {
            Id = Guid.NewGuid(),
            Name = "Delivery Truck #42",
            RegistrationNumber = "TRK-42-ABC",
            Make = "Ford",
            Model = "F-150",
            Year = 2023,
            Status = VehicleStatus.Available,
            IsOnline = true,
            LastLocation = new LocationDto
            {
                Latitude = 40.7128,
                Longitude = -74.0060,
                Timestamp = DateTime.UtcNow,
                Accuracy = 5.2,
                Speed = 45.5
            }
        };

        // Check if vehicle is online
        bool isOnline = vehicle.IsOnline();
        Console.WriteLine($"Vehicle online: {isOnline}"); // True

        // Check if vehicle is in a specific status
        bool isAvailable = vehicle.IsInStatus(VehicleStatus.Available);
        Console.WriteLine($"Vehicle is available: {isAvailable}"); // True

        // Get human-readable status string
        string statusString = vehicle.GetStatusString();
        Console.WriteLine($"Vehicle status: {statusString}"); // "Available"

        // Get location details
        string? locationDetails = vehicle.GetLocationDetails();
        Console.WriteLine($"Location: {locationDetails}");
        // Output: Location: Lat: 40.712800, Lng: -74.006000

        // Get formatted vehicle information
        string infoString = vehicle.GetInfoString();
        Console.WriteLine($"Vehicle info: {infoString}");
        // Output: Vehicle info: [guid-here] TRK-42-ABC - Delivery Truck #42 (Available)

        // Check if vehicle requires attention
        bool requiresAttention = vehicle.RequiresAttention();
        Console.WriteLine($"Vehicle requires attention: {requiresAttention}"); // False

        // Create a maintenance vehicle
        var maintenanceVehicle = new VehicleDto
        {
            Id = Guid.NewGuid(),
            Name = "Service Van #7",
            RegistrationNumber = "VAN-07-XYZ",
            Status = VehicleStatus.Maintenance,
            IsOnline = false
        };

        // Check attention requirement for maintenance vehicle
        bool maintenanceNeedsAttention = maintenanceVehicle.RequiresAttention();
        Console.WriteLine($"Maintenance vehicle requires attention: {maintenanceNeedsAttention}"); // True
    }
}
```

## TrackingServiceExtensions

`TrackingServiceExtensions` provides extension methods for `TrackingService` that add strongly-typed convenience methods for tracking session management. These extensions simplify working with tracking sessions by providing strongly-typed return values, automatic null handling, and simplified method signatures for common operations like starting, pausing, resuming, completing, and canceling tracking sessions.

### Usage Example

```csharp
using System;
using System.Threading.Tasks;
using SignalRMapRealtime.Services;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.Domain.Enums;

class Program
{
    static async Task Main()
    {
        // Create tracking service (typically injected in real applications)
        var trackingService = new TrackingService(
            new TrackingRepository(),
            new LocationRepository(),
            new RouteRepository(),
            new GeofenceService(null!, null!),
            null!);

        // Start a new tracking session
        int sessionId = await trackingService.StartTrackingSessionAsync(vehicleId: 1);
        Console.WriteLine($"Started tracking session: {sessionId}");

        // Get active session for a vehicle
        var activeSession = await trackingService.GetActiveSessionAsync(vehicleId: 1);
        Console.WriteLine($"Active session: {activeSession?.Id}, Status: {activeSession?.Status}");

        // Get session history for a vehicle
        var sessionHistory = await trackingService.GetSessionHistoryAsync(vehicleId: 1);
        Console.WriteLine($"Session history count: {sessionHistory.Count}");

        // Get sessions by status
        var pausedSessions = await trackingService.GetSessionsByStatusAsync(SessionStatus.Paused);
        Console.WriteLine($"Paused sessions: {pausedSessions.Count}");

        // Try to pause a session
        bool paused = await trackingService.TryPauseSessionAsync(sessionId);
        Console.WriteLine($"Session paused successfully: {paused}");

        // Try to resume a session
        bool resumed = await trackingService.TryResumeSessionAsync(sessionId);
        Console.WriteLine($"Session resumed successfully: {resumed}");

        // Try to complete a session
        bool completed = await trackingService.TryCompleteSessionAsync(sessionId);
        Console.WriteLine($"Session completed successfully: {completed}");

        // Get session details
        var sessionDetails = await trackingService.GetSessionDetailsAsync(sessionId);
        Console.WriteLine($"Session details: {sessionDetails?.Id}, Distance: {sessionDetails?.TotalDistanceKm} km");

        // Calculate session statistics
        double distance = await trackingService.GetSessionDistanceAsync(sessionId);
        double averageSpeed = await trackingService.GetSessionAverageSpeedAsync(sessionId);
        Console.WriteLine($"Session distance: {distance:F2} km, Average speed: {averageSpeed:F2} km/h");

        // Get expired sessions
        var expiredSessions = await trackingService.GetExpiredSessionsAsync();
        Console.WriteLine($"Expired sessions: {expiredSessions.Count}");

        // Try to cancel a session
        bool cancelled = await trackingService.TryCancelSessionAsync(sessionId, "Test cancellation");
        Console.WriteLine($"Session cancelled successfully: {cancelled}");
    }
}
```

## TrackingServiceValidation

`TrackingServiceValidation` provides validation helpers for tracking session parameters used by `TrackingService`. It offers methods to validate individual parameters (vehicle ID, session ID, session name, route ID, cancellation reason) and parameter sets for all tracking operations (start, pause, resume, complete, cancel). The class includes both validation methods that return error lists and convenience methods for quick validation checks and exception throwing.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.Services;

class Program
{
    static void Main()
    {
        // Validate individual parameters
        bool isValidVehicle = TrackingServiceValidation.IsValidVehicleId(42);
        Console.WriteLine($"Vehicle ID 42 is valid: {isValidVehicle}"); // True
        
        bool isValidSession = TrackingServiceValidation.IsValidSessionId(1);
        Console.WriteLine($"Session ID 1 is valid: {isValidSession}"); // True
        
        bool isValidName = TrackingServiceValidation.IsValidSessionName("Morning Delivery Run");
        Console.WriteLine($"Session name is valid: {isValidName}"); // True
        
        // Validate parameter sets for tracking operations
        var startErrors = TrackingServiceValidation.ValidateStartSessionParameters(
            vehicleId: 42,
            sessionName: "Morning Delivery Run",
            routeId: 5
        );
        
        if (startErrors.Count == 0)
        {
            Console.WriteLine("Start parameters are valid!");
        }
        else
        {
            Console.WriteLine("Validation errors:");
            foreach (var error in startErrors)
            {
                Console.WriteLine($"- {error}");
            }
        }
        
        // Validate cancellation parameters
        var cancelErrors = TrackingServiceValidation.ValidateCancelSessionParameters(
            sessionId: 1,
            reason: "Driver requested early completion"
        );
        
        if (cancelErrors.Count == 0)
        {
            Console.WriteLine("Cancellation parameters are valid!");
        }
        
        // Use Ensure methods to throw exceptions on invalid parameters
        try
        {
            TrackingServiceValidation.EnsureValidVehicleId(-1);
            Console.WriteLine("ERROR: Should have thrown exception");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"Correctly threw exception: {ex.Message}");
        }
        
        // Test invalid session ID
        try
        {
            TrackingServiceValidation.EnsureValidSessionId(0);
            Console.WriteLine("ERROR: Should have thrown exception");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"Correctly threw exception: {ex.Message}");
        }
    }
}
```

## RouteRepositoryValidation

`RouteRepositoryValidation` provides validation helpers for `RouteRepository` to ensure data integrity when querying route data. It offers methods to validate parameters for various route-related operations including vehicle-based queries, user-based queries, date ranges, completion status, and statistical aggregations. The validation methods return lists of human-readable error messages, making it easy to provide user feedback when invalid parameters are provided.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.Data.Repositories;

class Program
{
    static void Main()
    {
        // Validate RouteRepository instance
        var routeRepo = new RouteRepository();
        var repoErrors = RouteRepositoryValidation.Validate(routeRepo);
        Console.WriteLine($"RouteRepository is valid: {RouteRepositoryValidation.IsValid(routeRepo)}"); // True

        // Validate vehicle ID for GetActiveRoutesByVehicleAsync
        var vehicleErrors = RouteRepositoryValidation.ValidateParametersForGetActiveRoutesByVehicleAsync(42);
        Console.WriteLine($"Vehicle ID 42 validation errors: {vehicleErrors.Count}"); // 0

        // Validate invalid vehicle ID
        var invalidVehicleErrors = RouteRepositoryValidation.ValidateParametersForGetActiveRoutesByVehicleAsync(-1);
        Console.WriteLine("Invalid vehicle ID errors:");
        foreach (var error in invalidVehicleErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output: - Vehicle ID must be positive, but was -1.

        // Validate user ID for GetRoutesByUserAsync
        var userErrors = RouteRepositoryValidation.ValidateParametersForGetRoutesByUserAsync(1);
        Console.WriteLine($"User ID 1 validation errors: {userErrors.Count}"); // 0

        // Validate route ID for GetRouteWithDetailsAsync
        var routeErrors = RouteRepositoryValidation.ValidateParametersForGetRouteWithDetailsAsync(1);
        Console.WriteLine($"Route ID 1 validation errors: {routeErrors.Count}"); // 0

        // Validate date range for GetRoutesByDateRangeAsync
        var dateErrors = RouteRepositoryValidation.ValidateParametersForGetRoutesByDateRangeAsync(
            new DateTime(2024, 1, 1),
            new DateTime(2024, 12, 31)
        );
        Console.WriteLine($"Date range validation errors: {dateErrors.Count}"); // 0

        // Validate invalid date range (start after end)
        var invalidDateErrors = RouteRepositoryValidation.ValidateParametersForGetRoutesByDateRangeAsync(
            new DateTime(2024, 12, 31),
            new DateTime(2024, 1, 1)
        );
        Console.WriteLine("Invalid date range errors:");
        foreach (var error in invalidDateErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output: - Start date must be before or equal to end date.

        // Validate top count for GetLongestRoutesAsync
        var topErrors = RouteRepositoryValidation.ValidateParametersForGetLongestRoutesAsync(10);
        Console.WriteLine($"Top 10 routes validation errors: {topErrors.Count}"); // 0

        // Validate invalid top count (too large)
        var invalidTopErrors = RouteRepositoryValidation.ValidateParametersForGetLongestRoutesAsync(5000);
        Console.WriteLine("Invalid top count errors:");
        foreach (var error in invalidTopErrors)
        {
            Console.WriteLine($"- {error}");
        }
        // Output: - Top count 5000 is too large; maximum recommended is 1000.

        // Validate completion status for GetRoutesByCompletionAsync
        var completionErrors = RouteRepositoryValidation.ValidateParametersForGetRoutesByCompletionAsync(true);
        Console.WriteLine($"Completion status validation errors: {completionErrors.Count}"); // 0

        // Validate vehicle ID for GetAverageCompletionTimeAsync
        var avgTimeErrors = RouteRepositoryValidation.ValidateParametersForGetAverageCompletionTimeAsync(1);
        Console.WriteLine($"Average completion time validation errors: {avgTimeErrors.Count}"); // 0

        // Validate pending routes (no parameters to validate)
        var pendingErrors = RouteRepositoryValidation.ValidateParametersForGetPendingRoutesAsync();
        Console.WriteLine($"Pending routes validation errors: {pendingErrors.Count}"); // 0
    }
}
```

## LocationTrackingExceptionExtensions

`LocationTrackingExceptionExtensions` provides extension methods for handling and extracting information from location tracking exceptions. This utility class helps extract contextual information from specific exception types like `VehicleNotFoundException`, `AssetNotFoundException`, `TrackingSessionNotFoundException`, and `InvalidLocationException`, and provides helper methods to determine error types and format error messages.

### Usage Example

```csharp
using System;
using SignalRMapRealtime.Exceptions;

class Program
{
    static void Main()
    {
        try
        {
            // Simulate a location tracking operation that throws an exception
            throw new VehicleNotFoundException("Vehicle with ID 42 not found", 42);
        }
        catch (LocationTrackingException ex)
        {
            // Extract vehicle ID from the exception
            int? vehicleId = ex.GetVehicleId();
            Console.WriteLine($"Vehicle ID: {vehicleId}"); // Output: Vehicle ID: 42

            // Extract asset ID (returns null for VehicleNotFoundException)
            int? assetId = ex.GetAssetId();
            Console.WriteLine($"Asset ID: {assetId}"); // Output: Asset ID: 

            // Extract session ID (returns null for VehicleNotFoundException)
            int? sessionId = ex.GetSessionId();
            Console.WriteLine($"Session ID: {sessionId}"); // Output: Session ID: 

            // Get coordinates (returns null for non-location exceptions)
            ex.GetCoordinates(out double? latitude, out double? longitude);
            Console.WriteLine($"Coordinates: Latitude={latitude}, Longitude={longitude}");

            // Check if it's a not-found error
            bool isNotFound = ex.IsNotFoundError();
            Console.WriteLine($"Is not found error: {isNotFound}"); // Output: Is not found error: True

            // Check if it's an invalid location error
            bool isInvalidLocation = ex.IsInvalidLocationError();
            Console.WriteLine($"Is invalid location error: {isInvalidLocation}"); // Output: Is invalid location error: False

            // Get formatted error message
            string errorMessage = ex.ToErrorMessage();
            Console.WriteLine($"Error message: {errorMessage}");
            // Output: Error message: Vehicle with ID 42 not found | Vehicle ID: 42
        }

        // Example with InvalidLocationException
        try
        {
            throw new InvalidLocationException("Invalid coordinates provided", 181.0, -181.0);
        }
        catch (LocationTrackingException ex)
        {
            // Get coordinates from the exception
            ex.GetCoordinates(out double? latitude, out double? longitude);
            Console.WriteLine($"Invalid coordinates: Latitude={latitude}, Longitude={longitude}");

            // Check error types
            Console.WriteLine($"Is invalid location error: {ex.IsInvalidLocationError()}"); // Output: True
            Console.WriteLine($"Is not found error: {ex.IsNotFoundError()}"); // Output: False

            // Get formatted error message
            Console.WriteLine($"Error message: {ex.ToErrorMessage()}");
            // Output: Error message: Invalid coordinates provided | Coordinates: Latitude=181.000000, Longitude=-181.000000
        }
    }
}
```

## DomainModelBehaviorTests

`DomainModelBehaviorTests` contains unit tests that verify the behavioral contracts of domain models in the SignalRMapRealtime application. This test class validates that domain entities like `Vehicle`, `TrackingSession`, and `Asset` behave correctly under various conditions, ensuring proper state transitions, validation rules, and business logic execution. The tests use FluentAssertions for clear, readable assertions and cover edge cases such as null configurations, invalid operations, and argument validation.

### Usage Example

```csharp
using FluentAssertions;
using SignalRMapRealtime.Domain.Models;

class Program
{
    static void Main()
    {
        // Test Vehicle speed limit behavior
        var vehicle = new Vehicle
        {
            MaxSpeed = 100.0,
            LastLocation = new Location { Speed = 120.0 }
        };
        
        bool exceeded = vehicle.HasExceededSpeedLimit();
        Console.WriteLine($"Vehicle exceeded speed limit: {exceeded}"); // True
        
        // Test Vehicle with no speed limit configured
        var vehicleNoLimit = new Vehicle
        {
            MaxSpeed = null,
            LastLocation = new Location { Speed = 200.0 }
        };
        
        bool exceededNoLimit = vehicleNoLimit.HasExceededSpeedLimit();
        Console.WriteLine($"Vehicle with no limit exceeded: {exceededNoLimit}"); // False
        
        // Test TrackingSession state management
        var session = new TrackingSession();
        session.StartSession();
        Console.WriteLine($"Session status: {session.Status}"); // Active
        Console.WriteLine($"Session start time: {session.StartTime}");
        
        // Test that recording location throws when session is not active
        try
        {
            session.RecordLocation(new Location { Latitude = 51.5074, Longitude = -0.1278 });
            Console.WriteLine("ERROR: Should have thrown exception");
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"Correctly threw exception: {ex.Message}");
        }
        
        // Test Asset special handling validation
        var asset = new Asset { Name = "Fragile Electronics" };
        try
        {
            asset.EnableSpecialHandling(string.Empty);
            Console.WriteLine("ERROR: Should have thrown exception");
        }
        catch (ArgumentException ex)
        {
            Console.WriteLine($"Correctly threw exception: {ex.Message}");
        }
    }
}
```

## PlaybackServiceTests

`PlaybackServiceTests` contains unit tests for the `PlaybackService` class, which manages playback sessions for tracking data. The test class verifies functionality for retrieving playback states, building timelines from location data, obtaining playback statistics, and generating snapshots at specific timestamps. It ensures that the service correctly handles edge cases like unknown sessions, empty location data, and validates proper behavior across different scenarios.

### Usage Example

```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Moq;
using SignalRMapRealtime.Domain.Models;
using SignalRMapRealtime.Services;
using Xunit;

public class PlaybackServiceTestsExample
{
    private readonly PlaybackService _playbackService;
    private readonly Mock<IPlaybackRepository> _mockRepository;

    public PlaybackServiceTestsExample()
    {
        _mockRepository = new Mock<IPlaybackRepository>();
        _playbackService = new PlaybackService(_mockRepository.Object);
    }

    public async Task Example_GetPlaybackStateAsync_ForUnknownSession_ReturnsNull()
    {
        // Arrange
        var unknownSessionId = 999;
        _mockRepository.Setup(x => x.GetPlaybackStateAsync(unknownSessionId))
                     .ReturnsAsync((PlaybackState?)null);

        // Act
        var result = await _playbackService.GetPlaybackStateAsync(unknownSessionId);

        // Assert
        Assert.Null(result);
    }

    public async Task Example_GetActivePlaybacksAsync_WithNoActiveSessions_ReturnsEmptyList()
    {
        // Arrange
        _mockRepository.Setup(x => x.GetActivePlaybacksAsync())
                     .ReturnsAsync(new List<PlaybackSession>());

        // Act
        var result = await _playbackService.GetActivePlaybacksAsync();

        // Assert
        Assert.Empty(result);
    }

    public async Task Example_BuildTimelineAsync_ForSessionWithNoLocations_ReturnsNull()
    {
        // Arrange
        var sessionId = 1;
        _mockRepository.Setup(x => x.GetLocationsAsync(sessionId))
                     .ReturnsAsync(new List<Location>());

        // Act
        var result = await _playbackService.BuildTimelineAsync(sessionId);

        // Assert
        Assert.Null(result);
    }

    public async Task Example_BuildTimelineAsync_ForSessionWithLocations_ReturnsPopulatedTimeline()
    {
        // Arrange
        var sessionId = 1;
        var locations = new List<Location>
        {
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7128,
                Longitude = -74.0060,
                Timestamp = DateTime.UtcNow.AddMinutes(-10)
            },
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7484,
                Longitude = -73.9857,
                Timestamp = DateTime.UtcNow.AddMinutes(-5)
            }
        };
        _mockRepository.Setup(x => x.GetLocationsAsync(sessionId))
                     .ReturnsAsync(locations);

        // Act
        var result = await _playbackService.BuildTimelineAsync(sessionId);

        // Assert
        Assert.NotNull(result);
        Assert.NotEmpty(result.Points);
    }

    public async Task Example_GetPlaybackStatisticsAsync_ForValidSession_ReturnsStatistics()
    {
        // Arrange
        var sessionId = 1;
        var locations = new List<Location>
        {
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7128,
                Longitude = -74.0060,
                Timestamp = DateTime.UtcNow.AddMinutes(-10)
            },
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7484,
                Longitude = -73.9857,
                Timestamp = DateTime.UtcNow.AddMinutes(-5)
            }
        };
        _mockRepository.Setup(x => x.GetLocationsAsync(sessionId))
                     .ReturnsAsync(locations);

        // Act
        var result = await _playbackService.GetPlaybackStatisticsAsync(sessionId);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.TotalDistanceKm > 0);
        Assert.True(result.DurationMinutes > 0);
    }

    public async Task Example_GetSnapshotAtTimestampAsync_ForSessionWithData_ReturnsFrame()
    {
        // Arrange
        var sessionId = 1;
        var timestamp = DateTime.UtcNow.AddMinutes(-7);
        var locations = new List<Location>
        {
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7128,
                Longitude = -74.0060,
                Timestamp = DateTime.UtcNow.AddMinutes(-10)
            },
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7484,
                Longitude = -73.9857,
                Timestamp = timestamp
            },
            new Location
            {
                Id = Guid.NewGuid(),
                VehicleId = Guid.NewGuid(),
                Latitude = 40.7580,
                Longitude = -73.9855,
                Timestamp = DateTime.UtcNow.AddMinutes(-3)
            }
        };
        _mockRepository.Setup(x => x.GetLocationsAsync(sessionId))
                     .ReturnsAsync(locations);

        // Act
        var result = await _playbackService.GetSnapshotAtTimestampAsync(sessionId, timestamp);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Vehicle);
        Assert.Equal(timestamp, result.Timestamp);
    }
}
```

## GeofenceServiceTests

`GeofenceServiceTests` contains unit tests for the `GeofenceService` class, which manages geofence zone registration, removal, and location checking functionality. The test class verifies that zones can be registered and removed correctly, and that vehicle locations are properly evaluated against geofence boundaries to generate boundary-crossing alerts (entry/exit events). Tests cover both circle and polygon zone shapes and ensure that alerts are only emitted on state changes, preventing duplicate alerts for vehicles that remain inside zones.

### Usage Example

```csharp
using System;
using System.Threading.Tasks;
using FluentAssertions;
using SignalRMapRealtime.DTOs;
using SignalRMapRealtime.Services;

class Program
{
    static async Task Main()
    {
        // Create the geofence service
        var eventBus = new InMemoryEventBus();
        var service = new GeofenceService(eventBus, Microsoft.Extensions.Logging.Abstractions.NullLogger<GeofenceService>.Instance);

        // Register a new circular geofence zone (500m radius around London coordinates)
        var newZone = new CreateGeofenceDto
        {
            Name = "Central London Zone",
            Type = GeofenceType.Circle,
            IsActive = true,
            CenterLatitude = 51.5074,
            CenterLongitude = -0.1278,
            RadiusKm = 0.5, // 500 meters
            Description = "Restricted area in central London"
        };

        var registeredZone = await service.RegisterZoneAsync(newZone);
        Console.WriteLine($"Registered zone: {registeredZone.Id} - {registeredZone.Name}");

        // Get all active zones
        var activeZones = await service.GetActiveZonesAsync();
        Console.WriteLine($"Active zones count: {activeZones.Count}");

        // Check vehicle location against geofences (vehicle enters the zone)
        var vehicleId = Guid.NewGuid();
        var alertsOnEntry = await service.CheckLocationAsync(vehicleId, 51.5074, -0.1278);
        Console.WriteLine($"Alerts on entry: {alertsOnEntry.Count}");
        if (alertsOnEntry.Count > 0)
        {
            Console.WriteLine($"  - Violation: {alertsOnEntry[0].ViolationType}");
            Console.WriteLine($"  - Vehicle: {alertsOnEntry[0].VehicleId}");
        }

        // Check vehicle location again (vehicle remains inside the zone - no duplicate alert)
        var alertsOnStay = await service.CheckLocationAsync(vehicleId, 51.5075, -0.1279);
        Console.WriteLine($"Alerts while staying inside: {alertsOnStay.Count}");

        // Move vehicle outside the zone (vehicle exits)
        var alertsOnExit = await service.CheckLocationAsync(vehicleId, 52.0, 1.0);
        Console.WriteLine($"Alerts on exit: {alertsOnExit.Count}");
        if (alertsOnExit.Count > 0)
        {
            Console.WriteLine($"  - Violation: {alertsOnExit[0].ViolationType}");
        }

        // Remove the zone
        var removed = await service.RemoveZoneAsync(registeredZone.Id);
        Console.WriteLine($"Zone removed: {removed}");

        // Verify zone is gone
        var remainingZones = await service.GetActiveZonesAsync();
        Console.WriteLine($"Remaining zones: {remainingZones.Count}");
    }
}
```

## SignalrMapRealtimeOptionsTests

`SignalrMapRealtimeOptionsTests` contains unit tests for the `SignalrMapRealtimeOptions` configuration class, which validates application settings for the SignalR Map Realtime application. The test class verifies configuration validation rules for the main options object and all its nested configuration sections including AppInfo, HealthChecks, ApiKeyAuthentication, Performance, SignalRHubs, WebSockets, BackgroundJobs, and Security. Tests ensure that invalid configurations (wrong API versions, invalid environments, out-of-range values) are properly rejected while valid configurations pass validation.

### Usage Example

```csharp
using Microsoft.Extensions.Configuration;
using SignalRMapRealtime.Configuration;

class Program
{
    static void Main()
    {
        // Create valid configuration
        var validConfig = new SignalrMapRealtimeOptions
        {
            AppInfo = new SignalrMapRealtimeOptions.AppInfoOptions
            {
                ApiVersion = "2.0.0",
                ApiTitle = "SignalR Map Realtime API",
                Environment = "Production",
                RequestTimeoutSeconds = 30,
                LocationUpdateIntervalSeconds = 60
            },
            HealthChecks = new SignalrMapRealtimeOptions.HealthCheckOptions { Enabled = true },
            ApiKeyAuthentication = new SignalrMapRealtimeOptions.ApiKeyAuthenticationOptions { Enabled = true },
            Performance = new SignalrMapRealtimeOptions.PerformanceOptions
            {
                EnableDetailedMetrics = true,
                MaxConcurrentConnections = 1000,
                MaxConnectionsPerHub = 50000
            },
            SignalRHubs = new SignalrMapRealtimeOptions.SignalRHubOptions
            {
                Enabled = true,
                MaxConnectionsPerHub = 1000
            },
            WebSockets = new SignalrMapRealtimeOptions.WebSocketOptions { Enabled = true },
            BackgroundJobs = new SignalrMapRealtimeOptions.BackgroundJobsOptions { Enabled = true },
            Security = new SignalrMapRealtimeOptions.SecurityOptions { EnableRateLimiting = true }
        };

        // Validate configuration
        bool isValid = validConfig.Validate(out var validationResults);
        Console.WriteLine($"Valid configuration: {isValid}");
        if (!isValid)
        {
            foreach (var result in validationResults)
            {
                Console.WriteLine($"Validation error: {result.ErrorMessage}");
            }
        }
    }
}
```

## GeoLocationBenchmarks

`GeoLocationBenchmarks` is a benchmark suite that measures the performance of geo-location related operations such as distance calculation, cardinal direction determination, bounding box calculation, and coordinate validation. It uses BenchmarkDotNet to provide detailed performance metrics including execution time, memory allocation, and other diagnostic information. This benchmark class helps identify performance bottlenecks in location-based calculations used throughout the application.

### Usage Example

```csharp
using BenchmarkDotNet.Running;
using SignalRMapRealtime.Utilities;
using SignalRMapRealtime.Domain.Models;

class Program
{
    static void Main()
    {
        // Create test locations
        var location1 = new Location { Latitude = 40.7128, Longitude = -74.0060 }; // New York
        var location2 = new Location { Latitude = 34.0522, Longitude = -118.2437 }; // Los Angeles
        
        // Calculate distance between two points (benchmark method)
        double distance = GeoLocationExtensions.DistanceBetween(
            location1.Latitude, location1.Longitude,
            location2.Latitude, location2.Longitude
        );
        Console.WriteLine($"Distance: {distance:F2} km");
        
        // Get cardinal direction from an angle
        string direction = GeoLocationExtensions.GetCardinalDirection(45.0); // NE
        Console.WriteLine($"Cardinal direction: {direction}");
        
        // Calculate bounding box for a location with radius
        var boundingBox = location1.GetBoundingBox(10.0); // 10km radius
        Console.WriteLine($"Bounding box: MinLat={boundingBox.Item1:F6}, MaxLat={boundingBox.Item2:F6}, " +
                         $"MinLng={boundingBox.Item3:F6}, MaxLng={boundingBox.Item4:F6}");
        
        // Validate coordinates
        bool isValid = location1.Latitude.IsValidCoordinate(location1.Longitude);
        Console.WriteLine($"Coordinates valid: {isValid}");
        
        // Run all benchmarks
        BenchmarkRunner.Run<GeoLocationBenchmarks>();
    }
}
```
using SignalRMapRealtime.Configuration;

class Program
{
    static void Main()
    {
        // Create valid configuration
        var validConfig = new SignalrMapRealtimeOptions
        {
            AppInfo = new SignalrMapRealtimeOptions.AppInfoOptions
            {
                ApiVersion = "2.0.0",
                ApiTitle = "SignalR Map Realtime API",
                Environment = "Production",
                RequestTimeoutSeconds = 30,
                LocationUpdateIntervalSeconds = 60
            },
            HealthChecks = new SignalrMapRealtimeOptions.HealthCheckOptions { Enabled = true },
            ApiKeyAuthentication = new SignalrMapRealtimeOptions.ApiKeyAuthenticationOptions { Enabled = true },
            Performance = new SignalrMapRealtimeOptions.PerformanceOptions
            {
                EnableDetailedMetrics = true,
                MaxConcurrentConnections = 1000,
                MaxConnectionsPerHub = 50000
            },
            SignalRHubs = new SignalrMapRealtimeOptions.SignalRHubOptions
            {
                Enabled = true,
                MaxConnectionsPerHub = 1000
            },
            WebSockets = new SignalrMapRealtimeOptions.WebSocketOptions { Enabled = true },
            BackgroundJobs = new SignalrMapRealtimeOptions.BackgroundJobsOptions { Enabled = true },
            Security = new SignalrMapRealtimeOptions.SecurityOptions { EnableRateLimiting = true }
        };

        // Validate configuration
        bool isValid = validConfig.Validate(out var validationResults);
        Console.WriteLine($"Valid configuration: {isValid}");
        if (!isValid)
        {
            foreach (var result in validationResults)
            {
                Console.WriteLine($"Validation error: {result.ErrorMessage}");
            }
        }

        // Create invalid configuration (out of range values)
        var invalidConfig = new SignalrMapRealtimeOptions
        {
            AppInfo = new SignalrMapRealtimeOptions.AppInfoOptions
            {
                ApiVersion = "2.0.0",
                ApiTitle = "SignalR Map Realtime API",
                Environment = "Production",
                RequestTimeoutSeconds = 2, // Too low (< 5)
                LocationUpdateIntervalSeconds = 700 // Too high (> 600)
            },
            HealthChecks = new SignalrMapRealtimeOptions.HealthCheckOptions { Enabled = true },
            ApiKeyAuthentication = new SignalrMapRealtimeOptions.ApiKeyAuthenticationOptions { Enabled = true },
            Performance = new SignalrMapRealtimeOptions.PerformanceOptions
            {
                EnableDetailedMetrics = true,
                MaxConcurrentConnections = 99, // Too low (< 100)
                MaxConnectionsPerHub = 50000
            },
            SignalRHubs = new SignalrMapRealtimeOptions.SignalRHubOptions
            {
                Enabled = true,
                MaxConnectionsPerHub = 50001 // Too high (> 50000)
            },
            WebSockets = new SignalrMapRealtimeOptions.WebSocketOptions { Enabled = true },
            BackgroundJobs = new SignalrMapRealtimeOptions.BackgroundJobsOptions { Enabled = true },
            Security = new SignalrMapRealtimeOptions.SecurityOptions { EnableRateLimiting = true }
        };

        // Validate invalid configuration
        isValid = invalidConfig.Validate(out validationResults);
        Console.WriteLine($"Invalid configuration: {isValid}");
        foreach (var result in validationResults)
        {
            Console.WriteLine($"Expected validation error: {result.ErrorMessage}");
        }

        // Verify section name
        string sectionName = SignalrMapRealtimeOptions.SectionName;
        Console.WriteLine($"Configuration section name: {sectionName}");

        // Verify default values
        var defaultOptions = new SignalrMapRealtimeOptions();
        Console.WriteLine($"Default API version: {defaultOptions.AppInfo.ApiVersion}");
        Console.WriteLine($"Default environment: {defaultOptions.AppInfo.Environment}");
        Console.WriteLine($"Default performance metrics enabled: {defaultOptions.Performance.EnableDetailedMetrics}");
        Console.WriteLine($"Default SignalR hubs enabled: {defaultOptions.SignalRHubs.Enabled}");
    }
}
```

## LocationHub and RoutePlaybackHub

`LocationHub` (`/hubs/location`) and `RoutePlaybackHub` (`/hubs/playback`) are the SignalR endpoints a map client talks to. `LocationHub` pushes live vehicle positions, status changes, alerts and fleet status into per-vehicle and per-fleet groups. `RoutePlaybackHub` runs historical replays of a tracking session: the client starts a playback, receives a continuous `PlaybackFrame` stream, and controls it (pause, resume, seek, speed) from the same connection. Both hubs are protected by the API key scheme and are mapped in `Program.cs`.

Every client method is invoked with `connection.invoke(...)`, and every reply or broadcast arrives through `connection.on(...)`. Replies are sent to the caller only; broadcasts go to the group that the method targets.

### Usage Example

```javascript
const apiKey = "<client-api-key>";

// Live tracking: LocationHub
const locations = new signalR.HubConnectionBuilder()
    .withUrl("https://localhost:5001/hubs/location", { headers: { "X-API-Key": apiKey } })
    .withAutomaticReconnect()
    .build();

locations.on("PositionSnapshot", snapshot => console.log("Snapshot:", snapshot.length));
locations.on("VehicleStatusChanged", evt => console.log("Status:", evt.vehicleId, evt.newStatus));
locations.on("Alert", alert => console.log("Alert:", alert.alertType, alert.message));
locations.on("FleetStatusUpdated", status => console.log("Fleet:", status.fleetName, status.percentage + "%"));
locations.on("Error", message => console.warn("Hub error:", message));

// Reconnect: subscribe again (groups are not restored automatically) and resync markers
locations.onreconnected(async () => {
    await locations.invoke("SubscribeToVehicles", [101, 102, 103]);
    await locations.invoke("RequestAllVehicleLocations");
});

await locations.start();
await locations.invoke("SubscribeToVehicles", [101, 102, 103]);
await locations.invoke("SubscribeToFleet", "north");
await locations.invoke("RequestAllVehicleLocations");
await locations.invoke("RequestOnlineVehicleCount");

// Historical replay: RoutePlaybackHub
const playback = new signalR.HubConnectionBuilder()
    .withUrl("https://localhost:5001/hubs/playback", { headers: { "X-API-Key": apiKey } })
    .withAutomaticReconnect()
    .build();

let playbackId = null;

playback.on("PlaybackStarted", evt => { playbackId = evt.playbackId; });
playback.on("PlaybackFrame", frame => drawFrame(frame));
playback.on("PlaybackSpeedChanged", evt => console.log("Speed:", evt.speedMultiplier));
playback.on("PlaybackCompleted", () => console.log("Playback finished"));
playback.on("PlaybackError", err => console.warn("Playback error:", err.error));

await playback.start();
await playback.invoke("StartPlayback", { sessionId: 42, speedMultiplier: 2.0, loop: false });

// Once PlaybackStarted has arrived, control the session by its id
await playback.invoke("PausePlayback", playbackId);
await playback.invoke("SeekTo", playbackId, "2026-10-01T08:00:00Z");
await playback.invoke("ResumePlayback", playbackId);
await playback.invoke("StopPlayback", playbackId);
```

### LocationHub client methods

Methods that change group membership or broadcast to a group are listed above in *Client-to-server methods*. The hub also exposes these subscription and query methods:

| Method | Behaviour |
|--------|-----------|
| `SubscribeToVehicle(int vehicleId)` / `UnsubscribeFromVehicle(int vehicleId)` | Adds or removes the caller from group `vehicle-{id}`. Replies with `SubscribedToVehicle` / `UnsubscribedFromVehicle`. |
| `SubscribeToVehicles(int[] ids)` | Adds the caller to each `vehicle-{id}` group. IDs that are not positive are skipped. Replies with `SubscribedToVehicles`; an empty array replies with `Error`. |
| `SubscribeToFleet(string fleetName)` / `UnsubscribeFromFleet(string fleetName)` | Adds or removes the caller from group `fleet-{name}`. Replies with `SubscribedToFleet` / `UnsubscribedFromFleet`. |
| `RequestVehicleLocation(int vehicleId)` | Replies with `VehicleLocation` containing the latest stored location (or `null`). |
| `RequestAllVehicleLocations()` | Replies with `PositionSnapshot`: the last known location of every online vehicle. |
| `RequestOnlineVehicleCount()` | Replies with `OnlineVehicleCount`. |
| `Ping()` | Replies with `Pong`. Lets a client check that the connection is alive. |

Group membership is per connection. After a reconnect the client must subscribe again; `withAutomaticReconnect()` does not restore groups.

### RoutePlaybackHub client methods

| Method | Behaviour |
|--------|-----------|
| `StartPlayback(StartPlaybackRequest)` | Creates a playback session for `SessionId` (a tracking session with location history), adds the caller to group `playback-{playbackId}` and replies with `PlaybackStarted`. Request fields: `sessionId`, `speedMultiplier` (default `1.0`), `startFromTimestamp` (optional UTC), `loop` (default `false`). |
| `PausePlayback(Guid playbackId)` / `ResumePlayback(Guid playbackId)` | Pause or resume frame emission from the retained cursor. Broadcasts `PlaybackPaused` / `PlaybackResumed` with the session state to the group. |
| `StopPlayback(Guid playbackId)` | Broadcasts `PlaybackStopped` to the group, tears the session down and removes the caller from the group. |
| `SeekTo(Guid playbackId, DateTime timestamp)` | Moves the cursor to the recorded frame closest to `timestamp` (clamped to the session range). Broadcasts `PlaybackSeeked`. |
| `SetSpeed(Guid playbackId, double speedMultiplier)` | Changes the speed of a running or paused session, clamped to the engine range. Broadcasts `PlaybackSpeedChanged`. |
| `SetPlaybackSpeed(int sessionId, double multiplier)` | Same as `SetSpeed`, but addressed by tracking session ID and clamped to 0.25x-8x. Replies with `PlaybackError` if no active playback exists for that session. |
| `SubscribeToPlayback(Guid playbackId)` / `UnsubscribeFromPlayback(Guid playbackId)` | Lets a second client observe an existing session without starting one. Subscribing replies with `SubscribedToPlayback` containing the current state. |
| `GetPlaybackState(Guid playbackId)` | Replies with `PlaybackState`. |
| `RequestTimeline(int sessionId)` | Replies with `TimelineReady`: the annotated journey timeline. |
| `RequestSnapshot(int sessionId, DateTime timestamp)` | Replies with `SnapshotReady`: the vehicle state at the closest recorded moment, without starting a stream. |
| `RequestStatistics(int sessionId)` | Replies with `StatisticsReady`: aggregated statistics for the session. |

### Server-to-client events

| Event | Sent to | Payload |
|-------|---------|---------|
| `PositionSnapshot`, `VehicleLocation`, `OnlineVehicleCount`, `Pong` | Caller | Reply to a query |
| `SubscribedToVehicle(s)`, `UnsubscribedFromVehicle`, `SubscribedToFleet`, `UnsubscribedFromFleet` | Caller | Confirmation of group change |
| `VehicleStatusChanged`, `AssetRemoved`, `RouteProgressUpdated`, `Alert`, `VehicleStale`, `VehicleActive` | Vehicle group | Broadcast from the device/ingest methods above |
| `FleetStatusUpdated` | Fleet group | `{ fleetName, onlineCount, totalCount, percentage, timestamp }` |
| `PlaybackStarted` | Caller | `{ playbackId, sessionId, appliedSpeedMultiplier, loop, startedAt }` |
| `PlaybackFrame` | Playback group | `PlaybackFrameDto`, streamed continuously by `RoutePlaybackService` |
| `PlaybackPaused`, `PlaybackResumed`, `PlaybackSeeked`, `PlaybackSpeedChanged`, `PlaybackStopped` | Playback group | Session state or `{ playbackId, ... }` |
| `PlaybackCompleted` | Playback group | Sent by `RoutePlaybackService` when the replay finishes |
| `SubscribedToPlayback`, `UnsubscribedFromPlayback`, `PlaybackState` | Caller | Confirmation or state |
| `TimelineReady`, `SnapshotReady`, `StatisticsReady` | Caller | `RouteTimelineDto`, `PlaybackFrameDto`, `PlaybackStatisticsDto` |
| `PlaybackError` | Caller | `{ playbackId?, sessionId?, error }` |

Playback failures are reported as `PlaybackError` with an `error` message; hub methods do not throw to the client. Anonymous payloads are serialized in camelCase by the default SignalR JSON protocol, so handlers read `evt.playbackId` and `err.error`.

### Authorization

Both hubs require API key authentication. Methods that broadcast to other clients on behalf of devices (`SendLocationUpdate`, `NotifyAssetRemoved`, `BroadcastVehicleStatusChange`, `SendAlert`, `NotifyVehicleStaleAsync`) additionally require the `device` or `ingest` role. Playback methods are available to any authenticated client.

### Configuration

- `SignalRHubs:MaxConnectionsPerHub` limits concurrent connections per hub (see *Configuration* in *Real-Time Map Hub*).
- `SetPlaybackSpeed` always clamps the multiplier to 0.25x-8x in the hub; `StartPlayback` and `SetSpeed` rely on the playback engine's own range.

## ClusteringController

`ClusteringController` is an API controller that computes location clusters and density heatmaps from the stored location history. Results are calculated on demand, not cached, so each request reads the history for the requested window. Points are bucketed into a geographic grid whose cell edge is set by `gridCellKm` (default 0.5 km, clamped to a minimum of 0.1 km). Clusters are intended for marker clustering at lower zoom levels, and heatmap tiles carry a normalised `Intensity` between 0.0 and 1.0 relative to the busiest tile in the response.

Both endpoints accept the same query parameters. Every parameter is optional:

| Parameter | Type | Behaviour |
|-----------|------|-----------|
| `vehicleId` | `int?` | Restricts results to one vehicle's location history |
| `from` | `DateTime?` (UTC) | Start of the time window. Defaults to 24 hours ago |
| `to` | `DateTime?` (UTC) | End of the time window. Defaults to now |
| `gridCellKm` | `double` | Grid cell edge length in km. Defaults to 0.5, minimum 0.1 |
| `minLatitude`, `maxLatitude` | `double?` | Optional southern and northern bounding-box limits |
| `minLongitude`, `maxLongitude` | `double?` | Optional western and eastern bounding-box limits |

| Method | Route | Response payload | Behaviour |
|--------|-------|------------------|-----------|
| `GET` | `api/Clustering/clusters` | `ApiResponse<ClusterResponseDto>` | Groups points into clusters, each with a centroid, a point count and a bounding box |
| `GET` | `api/Clustering/heatmap` | `ApiResponse<HeatmapResponseDto>` | Returns density tiles ordered by descending intensity, plus `TotalSamples` and `MaxCount` |

If the computation fails, both endpoints return `400 Bad Request` with an `ErrorResponse` that carries the request's trace identifier. The error is logged on the server.

### Usage Example

```csharp
using System;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Clusters for the last 24 hours across the whole fleet (default window and grid)
        var clustersResponse = await client.GetAsync("api/Clustering/clusters");
        var clusters = await clustersResponse.Content.ReadFromJsonAsync<ApiResponse<ClusterResponseDto>>();
        Console.WriteLine($"Clusters: {clusters?.Data?.Clusters.Count} from {clusters?.Data?.TotalPoints} points");

        // Clusters for one vehicle over an explicit window, using a 1 km grid
        var from = DateTime.UtcNow.AddDays(-7).ToString("O");
        var to = DateTime.UtcNow.ToString("O");
        var vehicleClustersResponse = await client.GetAsync(
            $"api/Clustering/clusters?vehicleId=42&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}&gridCellKm=1.0");
        var vehicleClusters = await vehicleClustersResponse.Content.ReadFromJsonAsync<ApiResponse<ClusterResponseDto>>();
        foreach (var cluster in vehicleClusters?.Data?.Clusters ?? Array.Empty<LocationClusterDto>())
        {
            Console.WriteLine($"Cluster at {cluster.CenterLatitude:F4}, {cluster.CenterLongitude:F4}: {cluster.Count} points");
        }

        // Heatmap limited to a bounding box, with the hottest tiles listed first
        var heatmapResponse = await client.GetAsync(
            "api/Clustering/heatmap?minLatitude=50.3&maxLatitude=50.6&minLongitude=30.3&maxLongitude=30.7&gridCellKm=0.25");
        var heatmap = await heatmapResponse.Content.ReadFromJsonAsync<ApiResponse<HeatmapResponseDto>>();
        Console.WriteLine($"Heatmap samples: {heatmap?.Data?.TotalSamples}, peak tile count: {heatmap?.Data?.MaxCount}");

        foreach (var point in heatmap?.Data?.Points.Take(5) ?? Array.Empty<HeatmapPointDto>())
        {
            Console.WriteLine($"Tile {point.Latitude:F4}, {point.Longitude:F4}: intensity {point.Intensity:F2} ({point.Count} samples)");
        }
    }
}
```

## WebhooksController

`WebhooksController` is an API controller that receives webhook callbacks from external services. Every endpoint verifies an HMAC-SHA256 signature over the raw request body before anything is deserialized or processed, and then checks a timestamp header to reject replayed requests. Requests that fail either check are rejected with `401 Unauthorized` and never reach the webhook handler. Valid payloads are passed to `IWebhookHandler`, which publishes the matching domain events on the event bus.

Signatures are computed over the exact UTF-8 bytes of the JSON body and sent as a hex-encoded HMAC-SHA256 digest. An optional `sha256=` prefix is accepted. Each provider uses its own shared secret, read from configuration under `Webhooks:<Provider>:Secret`. If a secret is missing or empty, every request from that provider is rejected.

| Method | Route | Signature header | Timestamp tolerance (default) | Secret configuration key |
|--------|-------|------------------|-------------------------------|--------------------------|
| `POST` | `api/Webhooks/tracking-service` | `X-Signature: <hex>` | 5 minutes | `Webhooks:TrackingService:Secret` |
| `POST` | `api/Webhooks/notification-service` | `X-Webhook-Secret: <hex>` | 10 minutes | `Webhooks:NotificationService:Secret` |
| `POST` | `api/Webhooks/route-optimization` | `Authorization: Bearer <hex>` | 15 minutes | `Webhooks:RouteOptimization:Secret` |

All three endpoints take the JSON body as a raw `string` and require `Content-Type: application/json`. Each request must also carry an `X-Timestamp` header containing the sender's Unix time in seconds. The request is rejected if the timestamp is more than the tolerance away from the server clock in either direction. Set a provider's entry under `Webhooks:TimestampToleranceMinutes` to `0` to turn timestamp checks off for that provider.

The payload fields the handler expects for each provider:

| Provider | Required fields |
|----------|-----------------|
| `tracking-service` | `VehicleId` (GUID), `Latitude`, `Longitude`, `Timestamp`; optional `Speed`, `Heading`, `Accuracy` |
| `notification-service` | `DeliveryId` (GUID), `Status`, `Timestamp` |
| `route-optimization` | `RouteId` (GUID), `OptimizationScore`, `Timestamp` |

Responses:

| Status | Body | When |
|--------|------|------|
| `200 OK` | `{ "success": true, "processedAt": "..." }` | The payload was verified and processed |
| `401 Unauthorized` | `{ "error": "Invalid signature" }` | Signature header is missing, malformed, or does not match, or no secret is configured |
| `401 Unauthorized` | `{ "error": "Request too old or timestamp invalid" }` | `X-Timestamp` is missing, unparseable, or outside the tolerance window |
| `400 Bad Request` | `{ "error": "..." }` | The handler rejected the payload, for example with `Invalid payload` |
| `400 Bad Request` | `{ "error": "Internal server error" }` | An unexpected exception was thrown while processing; it is logged on the server |

### Usage Example

```csharp
using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // The shared secret comes from the environment here; never hardcode it
        var secret = Environment.GetEnvironmentVariable("TRACKING_WEBHOOK_SECRET") ?? string.Empty;

        // Build the JSON body once. The signature must cover these exact bytes.
        var payload = $$"""
            {
              "VehicleId": "{{Guid.NewGuid()}}",
              "Latitude": 50.4501,
              "Longitude": 30.5234,
              "Speed": 42.5,
              "Heading": 180.0,
              "Accuracy": 5.0,
              "Timestamp": "{{DateTime.UtcNow:O}}"
            }
            """;

        // Hex-encoded HMAC-SHA256 of the UTF-8 body
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

        var request = new HttpRequestMessage(HttpMethod.Post, "api/Webhooks/tracking-service")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Signature", signature);
        request.Headers.Add("X-Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

        var response = await client.SendAsync(request);
        Console.WriteLine($"Webhook status: {(int)response.StatusCode}");

        var body = await response.Content.ReadAsStringAsync();
        Console.WriteLine($"Response: {body}");

        // A request with a wrong signature is rejected before any processing
        var forged = new HttpRequestMessage(HttpMethod.Post, "api/Webhooks/tracking-service")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        forged.Headers.Add("X-Signature", new string('0', 64));
        forged.Headers.Add("X-Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

        var forgedResponse = await client.SendAsync(forged);
        Console.WriteLine($"Forged webhook status: {(int)forgedResponse.StatusCode}"); // 401
    }
}
```

## API Key Authentication

Protected REST endpoints and SignalR hubs authenticate callers with an API key. The key is registered as the `ApiKey` authentication scheme by `AddApiKeyAuthentication` in `Program.cs`, and it is the default scheme, so `[Authorize]` validates API keys without naming a scheme. `LocationHub` names it explicitly with `AuthenticationSchemes = ApiKeyAuthenticationOptions.DefaultScheme`.

A request that presents a valid key is authenticated as the key's `Name`, and each entry in its `Scopes` becomes a role claim. Role-based policies such as `[Authorize(Roles = "device,ingest")]` therefore work with API keys.

### Sending the key

The plaintext key is sent in one of three places. The handler checks them in this order and uses the first one it finds:

| Location | Name | Use it for |
|----------|------|------------|
| HTTP header | `X-API-Key` | REST calls |
| Query string | `api_key` | Clients that cannot set headers |
| Query string | `access_token` | SignalR WebSocket connections, where custom headers are not available |

The `Authorization: Bearer` header is not read by this scheme. For SignalR, pass the key as a query parameter instead of relying on `AccessTokenProvider`.

```bash
curl -H "X-API-Key: $API_KEY" http://localhost:5000/api/Vehicle
```

```csharp
var apiKey = Environment.GetEnvironmentVariable("MAP_API_KEY") ?? string.Empty;

var connection = new HubConnectionBuilder()
    .WithUrl($"http://localhost:5000/hubs/location?access_token={Uri.EscapeDataString(apiKey)}")
    .WithAutomaticReconnect()
    .Build();
```

Query-string keys can end up in server and proxy logs. Use the header whenever the client can set it, and reserve `api_key` and `access_token` for clients that cannot.

### Configuring keys

Keys are read from `SignalRMapRealtime:ApiKeyAuthentication:Keys`. Only a SHA-256 hash of each key is stored in configuration. The plaintext key is never saved on the server:

```json
{
  "SignalRMapRealtime": {
    "ApiKeyAuthentication": {
      "Keys": [
        {
          "Name": "ingest-device-2026-10",
          "Sha256": "<64-character lowercase hex SHA-256 of the key>",
          "Scopes": [ "device", "ingest" ]
        }
      ]
    }
  }
}
```

Generate the hash from the plaintext key with either command:

```bash
echo -n 'your-key' | sha256sum
```

```csharp
var hash = ApiKeyVerifier.ComputeHash("your-key");
```

Each entry must have:

- A unique, non-blank `Name`. It appears in logs and identifies the key when rotating.
- A `Sha256` value of exactly 64 hexadecimal characters.
- `Scopes` that contain no blank entries. Scopes can be an empty list.

These rules are checked at startup. A malformed entry stops the application with a validation error instead of rejecting every request at runtime.

Several entries can be active at the same time. To rotate a key, add the new entry, move clients to the new key, and then remove the old entry. Use a long random value for each key, such as 32 bytes from a cryptographic random generator, because the stored hash is unsalted and a weak key could be guessed from it.

### Responses

| Status | Body | When |
|--------|------|------|
| `401 Unauthorized` | `{"error":"Unauthorized","message":"Authentication required or failed."}` | No key was sent, or the key does not match any configured entry, or no keys are configured |
| `403 Forbidden` | `{"error":"Forbidden","message":"You do not have permission to access this resource."}` | The key is valid, but the caller lacks a role required by the endpoint |

The handler logs the reason for each failure, but it never logs the presented key.

## RouteController

`RouteController` is an API controller that manages routes and delivery paths. A route is a named plan for a vehicle to follow, made up of an ordered sequence of waypoints. The controller provides CRUD endpoints for routes, a calculation endpoint that estimates the total distance and duration of a route's waypoints, and a GeoJSON export for mapping clients. Responses use the standardized `ApiResponse<T>` and `PaginatedResponse<T>` wrappers, and errors use `ErrorResponse`.

Waypoints are read from storage by the calculation and GeoJSON endpoints. This controller does not add, reorder, or remove waypoints.

| Method | Route | Description | Success status |
|--------|-------|-------------|----------------|
| `GET` | `api/Route?pageNumber=1&pageSize=20` | List routes with pagination | `200 OK` |
| `GET` | `api/Route/{id}` | Get a route by ID | `200 OK` |
| `POST` | `api/Route` | Create a route | `201 Created` (with a `Location` header) |
| `PUT` | `api/Route/{id}` | Update a route's name and description | `200 OK` |
| `DELETE` | `api/Route/{id}` | Delete a route | `204 No Content` |
| `POST` | `api/Route/{id}/calculate` | Calculate the total distance and estimated duration | `200 OK` |
| `GET` | `api/Route/{id}/geojson` | Export the route as a GeoJSON `LineString` | `200 OK` (`application/geo+json`) |

### Request details

- **Pagination:** `pageNumber` and `pageSize` default to `1` and `20`. `pageSize` is capped at `100`.
- **Create:** The body is a `RouteDto`. `Name` is required and must not be blank. Only `Name` and `Description` are saved. Other fields in the body, including `VehicleId`, are ignored.
- **Update:** The body is a `RouteDto`. Only `Name` and `Description` are changed. The body `Id` is optional. If it is supplied and does not match the `id` in the URL, the request is rejected.
- **Calculate:** Waypoints are ordered by `Sequence`. The distance is the sum of the great-circle distances between consecutive waypoints, in kilometres, rounded to two decimal places. The duration is the distance divided by an assumed average speed of 40 km/h, plus the sum of each waypoint's `EstimatedDurationMinutes`, rounded to whole minutes.
- **GeoJSON:** Returns the route geometry as a GeoJSON `LineString`, with the route metadata in the feature properties. The route must have at least one waypoint.

Responses:

| Status | When |
|--------|------|
| `400 Bad Request` | Create or update body fails validation (for example, a blank `Name`), or the body `Id` does not match the URL `id` |
| `404 Not Found` | No route exists with the given `id`. For `GET /geojson`, also returned when the route has no waypoints |
| `500 Internal Server Error` | An unexpected exception was thrown; it is logged on the server with the trace ID |

### Usage Example

```csharp
using System;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using SignalRMapRealtime.DTOs;

class Program
{
    static async Task Main()
    {
        var factory = new WebApplicationFactory<Program>();
        var client = factory.CreateClient();

        // Create a new route
        var newRoute = new RouteDto
        {
            Name = "Downtown Delivery Loop",
            Description = "Morning delivery run"
        };

        var createResponse = await client.PostAsJsonAsync("api/Route", newRoute);
        var createdRoute = await createResponse.Content.ReadFromJsonAsync<ApiResponse<RouteDto>>();
        Console.WriteLine($"Created route: {createdRoute?.Data?.Id}");

        // Get all routes with pagination
        var getAllResponse = await client.GetAsync("api/Route?pageNumber=1&pageSize=10");
        var allRoutes = await getAllResponse.Content.ReadFromJsonAsync<ApiResponse<PaginatedResponse<RouteDto>>>();
        Console.WriteLine($"Total routes: {allRoutes?.Data?.TotalCount}");

        // Get a specific route by ID
        var routeId = createdRoute?.Data?.Id;
        var getByIdResponse = await client.GetAsync($"api/Route/{routeId}");
        var singleRoute = await getByIdResponse.Content.ReadFromJsonAsync<ApiResponse<RouteDto>>();
        Console.WriteLine($"Route: {singleRoute?.Data?.Name}");

        // Update a route's name and description
        var updateRoute = new RouteDto
        {
            Id = routeId ?? 0,
            Name = "Downtown Delivery Loop - Updated",
            Description = "Afternoon delivery run"
        };
        var updateResponse = await client.PutAsJsonAsync($"api/Route/{routeId}", updateRoute);
        var updatedRoute = await updateResponse.Content.ReadFromJsonAsync<ApiResponse<RouteDto>>();
        Console.WriteLine($"Updated route: {updatedRoute?.Data?.Name}");

        // Calculate total distance and estimated duration from the stored waypoints
        var calculateResponse = await client.PostAsync($"api/Route/{routeId}/calculate", null);
        var calculation = await calculateResponse.Content.ReadFromJsonAsync<ApiResponse<object>>();
        Console.WriteLine($"Calculation: {calculation?.Data}");

        // Export the route as GeoJSON for a mapping client
        var geoJsonResponse = await client.GetAsync($"api/Route/{routeId}/geojson");
        var geoJson = await geoJsonResponse.Content.ReadAsStringAsync();
        Console.WriteLine($"GeoJSON status: {(int)geoJsonResponse.StatusCode}");

        // Delete the route
        var deleteResponse = await client.DeleteAsync($"api/Route/{routeId}");
        Console.WriteLine($"Delete status: {deleteResponse.StatusCode}");
    }
}
```

## Rate Limiting

`RateLimitingMiddleware` (registered by `UseRateLimiting()` in `Program.cs`) counts requests per client within a sliding window and returns `TooManyRequestsStatusCode` (429 by default) once the limit for the endpoint is reached. Limits are configured under the `RateLimiting` section.

The client is identified by the authenticated user ID when available, and otherwise by the IP address of the TCP connection (`HttpContext.Connection.RemoteIpAddress`). The middleware never reads `X-Forwarded-For`: that header is set by the client, so trusting it would let any caller pick a new bucket per request, or spoof an address listed in `WhitelistedIps`.

### Deployments behind a reverse proxy

Behind a reverse proxy or load balancer, the connection's `RemoteIpAddress` is the proxy's address, so every client would share one bucket. Configure ASP.NET Core's forwarded headers handling so the middleware sees the real client address, and only trust the proxies you control:

```csharp
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Parse("10.0.0.5"));          // your proxy's address
    // or trust a whole range:
    // options.KnownNetworks.Add(new IPNetwork(IPAddress.Parse("10.0.0.0"), 24));
});

// ...

app.UseForwardedHeaders();   // must run before UseRateLimiting()
app.UseRateLimiting();
```

`UseForwardedHeaders` rewrites `RemoteIpAddress` from `X-Forwarded-For` only when the request comes from a known proxy or network, and it walks the header from the right so a client cannot prepend its own entries. Without `KnownProxies`/`KnownNetworks`, the middleware ignores forwarded headers from every address except loopback. Do not clear `KnownProxies` and `KnownNetworks` to accept forwarded headers from any address: that brings back the spoofing described above.
