
using Fleck;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using rF2SharedMemoryNet.RF2Data.Structs;

namespace LMUTelemetryTest
{
    [SupportedOSPlatform("windows")]
    class Program
    {
        static async Task Main(string[] args)
        {
            // Shared memory reader
            MyMemoryReader? reader = null;
            object stateLock = new();

            // WebSocket server
            var server = new WebSocketServer("ws://0.0.0.0:8181");
            var clients = new List<IWebSocketConnection>();
            object clientLock = new();

            // Session recording
            string sessionDirectory = "sessions";
            Directory.CreateDirectory(sessionDirectory);

            StreamWriter? writer = null;
            int previousLap = -1;

            using var cts = new CancellationTokenSource();

            // Handle browser connections
            server.Start(connection =>
            {
                connection.OnOpen = () =>
                {
                    lock (clientLock)
                        clients.Add(connection);

                    Console.WriteLine("Client connected.");
                };

                connection.OnClose = () =>
                {
                    lock (clientLock)
                        clients.Remove(connection);

                    Console.WriteLine("Client disconnected.");
                };
            });

            // Check for LMU connection
            var connectionTask = Task.Run(async () =>
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    lock (stateLock)
                    {
                        if (reader == null)
                        {
                            try
                            {
                                Console.WriteLine("Attempting to connect to LMU...");

                                reader = new MyMemoryReader();

                                Console.WriteLine("LMU connected!");
                            }
                            catch (Exception e)
                            {
                                Console.WriteLine($"Connection failed:\n{e}");

                                if (e.InnerException != null)
                                {
                                    Console.WriteLine($"Inner exception:\n{e.InnerException}");
                                }
                            }
                        }
                    }

                    await Task.Delay(2000, cts.Token);
                }
            }, cts.Token);

            // Main telemetry loop
            var telemetryTask = Task.Run(async () =>
            {
                try
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        try
                        {
                            VehicleTelemetry? data;

                            lock (stateLock)
                            {
                                data = reader?.GetPlayerTelemetry();
                            }

                            if (!data.HasValue)
                            {
                                await Task.Delay(16, cts.Token);
                                continue;
                            }

                            var telemetry = data.Value;
                            var velocity = telemetry.LocalVelocity;

                            // Calculate speed in km/h
                            double speed = Math.Sqrt(
                                velocity.X * velocity.X +
                                velocity.Y * velocity.Y +
                                velocity.Z * velocity.Z
                            ) * 3.6;

                            speed = Math.Round(speed, 2);

                            // Driver inputs (0-100%)
                            double throttle = Math.Round(
                                telemetry.UnfilteredThrottle * 100, 2);

                            double brake = Math.Round(
                                telemetry.UnfilteredBrake * 100, 2);

                            // Lap information
                            int lap = telemetry.LapNumber + 1;
                            double elapsedTime = telemetry.ElapsedTime;

                            // Calculate time since the current lap started
                            double lapTime = elapsedTime - telemetry.LapStartTime;

                            // Track name
                            string trackName = Encoding.UTF8
                                .GetString(telemetry.TrackName)
                                .TrimEnd('\0');

                            // Create session file on first telemetry sample
                            if (writer == null)
                            {
                                string safeTrackName = string.Join(
                                    "_",
                                    trackName.Split(Path.GetInvalidFileNameChars())
                                );

                                string fileName = $"{safeTrackName}_{DateTime.Now:yyyyMMdd_HHmmss}.txt";

                                string filePath = Path.Combine(
                                    sessionDirectory, fileName);

                                writer = new StreamWriter(filePath, false);

                                Console.WriteLine($"Recording: {filePath}");
                            }

                            // Create telemetry JSON
                            string json = JsonSerializer.Serialize(new
                            {
                                speed,
                                throttle,
                                brake,
                                lap,
                                elapsedTime,
                                lapTime
                            });

                            // Write telemetry to file
                            await writer.WriteLineAsync(json);
                            await writer.FlushAsync();

                            // Detect lap changes
                            if (previousLap != -1 && lap != previousLap)
                            {
                                Console.WriteLine($"Started lap {lap}");
                            }

                            previousLap = lap;

                            // Display telemetry in console
                            Console.WriteLine(
                                $"Lap: {lap} | " +
                                $"Speed: {speed} km/h | " +
                                $"Throttle: {throttle}% | " +
                                $"Brake: {brake}%"
                            );

                            // Broadcast telemetry to connected clients
                            List<IWebSocketConnection> connectedClients;

                            lock (clientLock)
                                connectedClients = clients.ToList();

                            foreach (var client in connectedClients)
                            {
                                try
                                {
                                    client.Send(json);
                                }
                                catch
                                {
                                    // Client may have disconnected.
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine($"Telemetry error: {e.Message}");

                            // Reset reader so the connection task can retry
                            lock (stateLock)
                            {
                                reader?.Close();
                                reader = null;
                            }

                            await Task.Delay(1000, cts.Token);
                        }

                        await Task.Delay(16, cts.Token);
                    }
                }
                finally
                {
                    if (writer != null)
                    {
                        await writer.DisposeAsync();
                    }

                    lock (stateLock)
                    {
                        reader?.Close();
                        reader = null;
                    }
                }
            }, cts.Token);

            Console.WriteLine("Telemetry recorder running. Press Enter to exit.");
            Console.ReadLine();

            cts.Cancel();

            try
            {
                await Task.WhenAll(connectionTask, telemetryTask);
            }
            catch (OperationCanceledException)
            {
                // Normal application shutdown.
            }
        }
    }
}
