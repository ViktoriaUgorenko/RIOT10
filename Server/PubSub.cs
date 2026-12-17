using System.Collections.Concurrent;
using System.Globalization;

namespace ServerApp;

public static class FlowerDeliveryEventTypes
{
    public const string OrderCreated = "OrderCreated";
    public const string BouquetPrepared = "BouquetPrepared";
    public const string DeliveryArranged = "DeliveryArranged";
    public const string FloristAssigned = "FloristAssigned";
    public const string BouquetReserved = "BouquetReserved";

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        OrderCreated,
        BouquetPrepared,
        DeliveryArranged,
        FloristAssigned,
        BouquetReserved
    };

    public static bool IsSupported(string eventType) =>
        SupportedTypes.Contains(eventType);
}

public sealed record PubSubEvent
{
    private static long _lastEventId;

    public string EventId { get; }
    public string EventType { get; }
    public string EntityId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public int ClientId { get; }
    public IReadOnlyDictionary<string, string?> Data { get; }

    public PubSubEvent(
        string eventType,
        string entityId,
        int clientId = 0,
        IReadOnlyDictionary<string, string?>? data = null)
    {
        EventId = Interlocked.Increment(ref _lastEventId)
            .ToString(CultureInfo.InvariantCulture);
        EventType = eventType;
        EntityId = entityId;
        CreatedAtUtc = DateTimeOffset.UtcNow;
        ClientId = clientId;
        Data = data is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?>(data);
    }
}

public sealed record PubSubLogEntry(
    DateTimeOffset Timestamp,
    int ClientId,
    string EventId,
    string EventType,
    string Component,
    string Result,
    string Details)
{
    public override string ToString() =>
        $"[{Timestamp:HH:mm:ss.fff}] Client {ClientId} Event {EventType} " +
        $"({EventId}) {Component} → {Result}: {Details}";
}

public interface IEventSubscriber
{
    string Name { get; }
    bool IsAvailable { get; }
    Task HandleAsync(PubSubEvent @event, CancellationToken cancellationToken);
}

public sealed class EventSubscriber : IEventSubscriber
{
    private readonly ConcurrentQueue<PubSubEvent> _receivedEvents = new();
    private readonly Func<PubSubEvent, CancellationToken, Task>? _handler;
    private int _available = 1;
    private int _failuresRemaining;

    public string Name { get; }
    public bool IsAvailable => Volatile.Read(ref _available) == 1;
    public TimeSpan ProcessingDelay { get; }
    public IReadOnlyCollection<PubSubEvent> ReceivedEvents => _receivedEvents.ToArray();
    public IReadOnlyDictionary<string, int> EventCounts => _receivedEvents
        .GroupBy(@event => @event.EventType, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    public EventSubscriber(
        string name,
        TimeSpan? processingDelay = null,
        Func<PubSubEvent, CancellationToken, Task>? handler = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Имя Subscriber обязательно.", nameof(name));

        Name = name.Trim();
        ProcessingDelay = processingDelay ?? TimeSpan.Zero;
        if (ProcessingDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(processingDelay));

        _handler = handler;
    }

    public void SetAvailability(bool available) =>
        Volatile.Write(ref _available, available ? 1 : 0);

    public void FailNextAttempts(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));

        Interlocked.Add(ref _failuresRemaining, count);
    }
    public async Task HandleAsync(PubSubEvent @event, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
            throw new SubscriberUnavailableException($"Subscriber {Name} недоступен.");

        if (ProcessingDelay > TimeSpan.Zero)
            await Task.Delay(ProcessingDelay, cancellationToken).ConfigureAwait(false);

        if (!IsAvailable)
            throw new SubscriberUnavailableException($"Subscriber {Name} недоступен.");

        if (ConsumeFailure())
            throw new InvalidOperationException($"Subscriber {Name}: искусственная ошибка обработки.");

        if (_handler is not null)
            await _handler(@event, cancellationToken).ConfigureAwait(false);

        _receivedEvents.Enqueue(@event);
    }

    private bool ConsumeFailure()
    {
        while (true)
        {
            int current = Volatile.Read(ref _failuresRemaining);
            if (current <= 0)
                return false;

            if (Interlocked.CompareExchange(ref _failuresRemaining, current - 1, current) == current)
                return true;
        }
    }
}

public sealed class SubscriberUnavailableException : Exception
{
    public SubscriberUnavailableException(string message) : base(message) { }
}

public sealed class BrokerUnavailableException : BusinessException
{
    public BrokerUnavailableException(string message) : base(message) { }
}

public sealed record BrokerPublishResult(
    bool Accepted,
    string BrokerName,
    int PendingDeliveries,
    string? Error = null);

public sealed record PublishResult(
    bool Success,
    string? BrokerName,
    int PendingDeliveries,
    string? Error = null);


public sealed class EventBroker
{
//
    internal sealed class PendingDelivery(IEventSubscriber subscriber)
    {
        public IEventSubscriber Subscriber { get; } = subscriber;
        public bool Completed { get; set; }
        public int Attempts { get; set; }
    }

    internal sealed class PendingEvent(PubSubEvent @event, IReadOnlyList<PendingDelivery> deliveries)
    {
        public PubSubEvent Event { get; } = @event;
        public IReadOnlyList<PendingDelivery> Deliveries { get; } = deliveries;
        public bool IsCompleted => Deliveries.All(delivery => delivery.Completed);
    }

    internal sealed class SharedQueueState
    {
        internal object Gate { get; } = new();
        internal SemaphoreSlim DispatchGate { get; } = new(1, 1);
        internal List<PendingEvent> Events { get; } = new();
    }

    private readonly SharedQueueState _queueState;
    private readonly object _subscriptionsGate = new();
    private readonly Dictionary<string, List<IEventSubscriber>> _subscriptions =
        new(StringComparer.Ordinal);
    private readonly Action<PubSubLogEntry> _log;
    private readonly int _maxAttempts;
    private readonly TimeSpan _retryDelay;
    private int _available = 1;

    public string Name { get; }
    public bool IsAvailable => Volatile.Read(ref _available) == 1;

    public int PendingEventCount
    {
        get
        {
            lock (_queueState.Gate)
                return _queueState.Events.Count;
        }
    }

    public int PendingDeliveryCount
    {
        get
        {
            lock (_queueState.Gate)
            {
                return _queueState.Events.Sum(pending =>
                    pending.Deliveries.Count(delivery => !delivery.Completed));
            }
        }
    }

    public EventBroker(
        string name,
        Action<PubSubLogEntry>? log = null,
        int maxAttempts = 3,
        TimeSpan? retryDelay = null)
        : this(name, log, maxAttempts, retryDelay, new SharedQueueState())
    {
    }

    internal EventBroker(
        string name,
        Action<PubSubLogEntry>? log,
        int maxAttempts,
        TimeSpan? retryDelay,
        SharedQueueState queueState)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Имя Broker обязательно.", nameof(name));
        if (maxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        ArgumentNullException.ThrowIfNull(queueState);

        Name = name.Trim();
        _queueState = queueState;
        _log = log ?? (_ => { });
        _maxAttempts = maxAttempts;
        _retryDelay = retryDelay ?? TimeSpan.Zero;
        if (_retryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
    }


    public void SetAvailability(bool available) =>
        Volatile.Write(ref _available, available ? 1 : 0);


    public void Subscribe(IEventSubscriber subscriber, params string[] eventTypes)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(eventTypes);
        if (eventTypes.Length == 0)
            throw new ArgumentException("Необходимо указать хотя бы один тип события.", nameof(eventTypes));

        foreach (string eventType in eventTypes)
        {
            if (string.IsNullOrWhiteSpace(eventType) ||
                !FlowerDeliveryEventTypes.IsSupported(eventType))
            {
                throw new ArgumentException(
                    $"Неизвестный тип события: {eventType ?? "<null>"}.", nameof(eventTypes));
            }
        }

        lock (_subscriptionsGate)
        {
            foreach (string eventType in eventTypes.Distinct(StringComparer.Ordinal))
            {
                if (!_subscriptions.TryGetValue(eventType, out List<IEventSubscriber>? subscribers))
                {
                    subscribers = new List<IEventSubscriber>();
                    _subscriptions.Add(eventType, subscribers);
                }

                if (subscribers.Any(existing =>
                        ReferenceEquals(existing, subscriber) ||
                        string.Equals(existing.Name, subscriber.Name, StringComparison.Ordinal)))
                {
                    continue;
                }

                subscribers.Add(subscriber);
                WriteLog(
                    null,
                    Name,
                    "SUBSCRIBED",
                    $"{subscriber.Name} подписан на тип события {eventType}.");
            }
        }
    }

    public async Task<BrokerPublishResult> PublishAsync(
        PubSubEvent @event,
        CancellationToken cancellationToken = default)
    {
        ValidateEvent(@event);
        if (!IsAvailable)
            throw new BrokerUnavailableException($"Broker {Name} недоступен.");

        PendingEvent pending; 
        lock (_queueState.Gate)
        {
            if (!IsAvailable)
                throw new BrokerUnavailableException($"Broker {Name} недоступен.");

            IReadOnlyList<IEventSubscriber> recipients;
            lock (_subscriptionsGate)
            {
                recipients =
                    _subscriptions.TryGetValue(@event.EventType, out List<IEventSubscriber>? subscribers)
                        ? subscribers.ToArray()
                        : Array.Empty<IEventSubscriber>();
            }

            pending = new PendingEvent(
                @event,
                recipients.Select(subscriber => new PendingDelivery(subscriber)).ToArray());
            _queueState.Events.Add(pending);
        }

        WriteLog(@event, Name, "EVENT RECEIVED", "Событие принято в очередь.");
        if (pending.Deliveries.Count == 0)
            WriteLog(@event, Name, "NO SUBSCRIBERS", "На этот тип события нет подписчиков.");

        await DrainQueueAsync(cancellationToken).ConfigureAwait(false);
        int pendingDeliveries;
        lock (_queueState.Gate)
            pendingDeliveries = pending.Deliveries.Count(delivery => !delivery.Completed);

        return new BrokerPublishResult(
            true,
            Name,
            pendingDeliveries);
    }

    public async Task<int> RetryPendingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
            throw new BrokerUnavailableException($"Broker {Name} недоступен.");

        int pendingBefore = PendingEventCount;
        WriteLog(null, Name, "RETRY", $"Повторная доставка событий в очереди: {pendingBefore}.");
        await DrainQueueAsync(cancellationToken).ConfigureAwait(false);
        return PendingEventCount;
    }

    private async Task DrainQueueAsync(CancellationToken cancellationToken)
    {
        await _queueState.DispatchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PendingEvent[] snapshot;
            lock (_queueState.Gate)
                snapshot = _queueState.Events.ToArray();

            foreach (PendingEvent pending in snapshot)
            {
                if (!IsAvailable)
                    break;

                Task[] deliveries = pending.Deliveries
                    .Where(delivery => !delivery.Completed)
                    .Select(delivery => DeliverAsync(pending.Event, delivery, cancellationToken))
                    .ToArray();
                await Task.WhenAll(deliveries).ConfigureAwait(false);
            }

            lock (_queueState.Gate)
                _queueState.Events.RemoveAll(pending => pending.IsCompleted);
        }
        finally
        {
            _queueState.DispatchGate.Release();
        }
    }

    private async Task DeliverAsync(
        PubSubEvent @event,
        PendingDelivery delivery,
        CancellationToken cancellationToken)
    {

        for (int attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            if (!IsAvailable)
                return;

            delivery.Attempts++;
            long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            WriteLog(
                @event,
                delivery.Subscriber.Name,
                "DELIVERY START",
                $"{Name}: попытка {delivery.Attempts} началась.");

            try
            {
                await delivery.Subscriber.HandleAsync(@event, cancellationToken)
                    .ConfigureAwait(false);
                lock (_queueState.Gate)
                    delivery.Completed = true;
                WriteLog(
                    @event,
                    delivery.Subscriber.Name,
                    "SUCCESS",
                    $"{Name}: обработка завершена с попытки {delivery.Attempts} за " +
                    $"{System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:F0} мс.");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                string result = ex is SubscriberUnavailableException ? "UNAVAILABLE" : "FAIL";
                WriteLog(
                    @event,
                    delivery.Subscriber.Name,
                    result,
                    $"{Name}: попытка {delivery.Attempts} завершилась ошибкой за " +
                    $"{System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:F0} мс: " +
                    ex.Message);

                if (attempt < _maxAttempts && _retryDelay > TimeSpan.Zero)
                    await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void ValidateEvent(PubSubEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (string.IsNullOrWhiteSpace(@event.EventId) ||
            string.IsNullOrWhiteSpace(@event.EntityId) ||
            @event.CreatedAtUtc == default ||
            @event.Data is null)
        {
            throw new ArgumentException("Некорректное событие Pub/Sub.", nameof(@event));
        }

        if (!FlowerDeliveryEventTypes.IsSupported(@event.EventType))
            throw new ArgumentException($"Неизвестный тип события: {@event.EventType}.", nameof(@event));
    }

    private void WriteLog(
        PubSubEvent? @event,
        string component,
        string result,
        string details)
    {
        _log(new PubSubLogEntry(
            DateTimeOffset.UtcNow,
            @event?.ClientId ?? 0,
            @event?.EventId ?? "",
            @event?.EventType ?? "System",
            component,
            result,
            details));
    }
}

public sealed class EventPublisher 
{
    private readonly IReadOnlyList<EventBroker> _brokers;
    private readonly Action<PubSubLogEntry> _log;

    public EventPublisher(
        IEnumerable<EventBroker> brokers,
        Action<PubSubLogEntry>? log = null)
    {
        ArgumentNullException.ThrowIfNull(brokers);
        _brokers = brokers.ToArray();
        if (_brokers.Count == 0)
            throw new ArgumentException("Необходимо настроить хотя бы один Broker.", nameof(brokers));

        _log = log ?? (_ => { });
    }

    public async Task<PublishResult> PublishAsync(
        PubSubEvent @event,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (!FlowerDeliveryEventTypes.IsSupported(@event.EventType) ||
            string.IsNullOrWhiteSpace(@event.EntityId) ||
            @event.CreatedAtUtc == default ||
            @event.Data is null)
        {
            const string error = "Некорректное событие Pub/Sub.";
            WriteLog(@event, "PUBLISHER", "FAIL", error);
            return new PublishResult(false, null, 0, error);
        }

        WriteLog(@event, "PUBLISHER", "PUBLISH", "Событие передано Broker.");
        foreach (EventBroker broker in _brokers)
        {
            if (!broker.IsAvailable)
            {
                WriteLog(@event, broker.Name, "UNAVAILABLE", "Broker недоступен; проверяется следующий Broker.");
                continue;
            }

            try
            {
                BrokerPublishResult result =
                    await broker.PublishAsync(@event, cancellationToken).ConfigureAwait(false);
                WriteLog(
                    @event,
                    "PUBLISHER",
                    "SUCCESS",
                    $"Событие принято {broker.Name}; не завершено доставок: " +
                    $"{broker.PendingDeliveryCount}.");
                return new PublishResult(true, broker.Name, result.PendingDeliveries);
            }
            catch (BrokerUnavailableException ex)
            {
                WriteLog(@event, broker.Name, "UNAVAILABLE", ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteLog(@event, broker.Name, "ERROR", ex.Message);
            }
        }

        const string noBrokerError = "Все Broker недоступны; событие не опубликовано.";
        WriteLog(@event, "PUBLISHER", "FAIL", noBrokerError);
        return new PublishResult(false, null, 0, noBrokerError);
    }

    private void WriteLog(PubSubEvent @event, string component, string result, string details) =>
        _log(new PubSubLogEntry(
            DateTimeOffset.UtcNow,
            @event.ClientId,
            @event.EventId,
            @event.EventType,
            component,
            result,
            details));
}

public sealed record SubscriberStatus(
    string Name,
    bool Available,
    int ReceivedEvents,
    IReadOnlyDictionary<string, int> EventCounts,
    IReadOnlyCollection<string> EventTypes);

public sealed record BrokerStatus(string Name, bool Available, int PendingEvents);


public sealed class PubSubSystem
{
    private readonly object _gate = new();
    private readonly object _logGate = new();
    private readonly List<EventSubscriber> _subscribers = new();
    private readonly List<PubSubLogEntry> _logs = new();
    private readonly Dictionary<string, string[]> _eventTypesBySubscriber =
        new(StringComparer.Ordinal);

    public EventBroker PrimaryBroker { get; }
    public EventBroker SecondaryBroker { get; }
    public EventPublisher Publisher { get; }
    public ConsensusCluster Consensus { get; }
    public IReadOnlyList<EventSubscriber> Subscribers
    {
        get
        {
            lock (_gate)
                return _subscribers.ToArray();
        }
    }

    public IReadOnlyList<PubSubLogEntry> Logs
    {
        get
        {
            lock (_logGate)
                return _logs.ToArray();
        }
    }

    public PubSubSystem(
        Action<PubSubLogEntry>? log = null,
        int maxDeliveryAttempts = 3,
        TimeSpan? retryDelay = null)
    {
        void WriteLog(PubSubLogEntry entry)
        {
            lock (_logGate)
                _logs.Add(entry);
            log?.Invoke(entry);
        }

        var sharedQueue = new EventBroker.SharedQueueState();
        PrimaryBroker = new EventBroker("Broker-1", WriteLog, maxDeliveryAttempts, retryDelay, sharedQueue);
        SecondaryBroker = new EventBroker("Broker-2", WriteLog, maxDeliveryAttempts, retryDelay, sharedQueue);
        Publisher = new EventPublisher(new[] { PrimaryBroker, SecondaryBroker }, WriteLog);
        Consensus = new ConsensusCluster();


        AddSubscriber(
            "Logger",
            new[] { FlowerDeliveryEventTypes.OrderCreated, FlowerDeliveryEventTypes.BouquetPrepared,
                FlowerDeliveryEventTypes.DeliveryArranged, FlowerDeliveryEventTypes.FloristAssigned,
                FlowerDeliveryEventTypes.BouquetReserved },
            TimeSpan.FromMilliseconds(100));
        AddSubscriber(
            "FloristService",
            new[] { FlowerDeliveryEventTypes.OrderCreated, FlowerDeliveryEventTypes.BouquetPrepared },
            TimeSpan.FromMilliseconds(300));
        AddSubscriber(
            "NotificationService",
            new[] { FlowerDeliveryEventTypes.OrderCreated, FlowerDeliveryEventTypes.DeliveryArranged },
            TimeSpan.FromMilliseconds(200));
        AddSubscriber(
            "AnalyticsService",
            EnumEventTypes(),
            TimeSpan.FromMilliseconds(50));
    }

    public EventSubscriber AddSubscriber(
        string name,
        IEnumerable<string> eventTypes,
        TimeSpan? processingDelay = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Имя Subscriber обязательно.", nameof(name));
        ArgumentNullException.ThrowIfNull(eventTypes);
        string[] types = eventTypes.Distinct(StringComparer.Ordinal).ToArray();
        if (types.Length == 0)
            throw new ArgumentException("Необходимо указать хотя бы один тип события.", nameof(eventTypes));

        var subscriber = new EventSubscriber(name, processingDelay);
        lock (_gate)
        {
            if (_subscribers.Any(existing =>
                    string.Equals(existing.Name, subscriber.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Subscriber {subscriber.Name} уже зарегистрирован.");
            }

            PrimaryBroker.Subscribe(subscriber, types);
            SecondaryBroker.Subscribe(subscriber, types);
            _subscribers.Add(subscriber);
            _eventTypesBySubscriber.Add(subscriber.Name, types);
        }

        return subscriber;
    }

    public IReadOnlyList<BrokerStatus> GetBrokerStatuses() =>
    [
        new BrokerStatus(PrimaryBroker.Name, PrimaryBroker.IsAvailable, PrimaryBroker.PendingEventCount),
        new BrokerStatus(SecondaryBroker.Name, SecondaryBroker.IsAvailable, SecondaryBroker.PendingEventCount)
    ];

    public IReadOnlyList<SubscriberStatus> GetSubscriberStatuses()
    {
        lock (_gate)
        {
            return _subscribers.Select(subscriber => new SubscriberStatus(
                subscriber.Name,
                subscriber.IsAvailable,
                subscriber.ReceivedEvents.Count,
                subscriber.EventCounts,
                _eventTypesBySubscriber[subscriber.Name])).ToArray();
        }
    }

    public void SetAvailability(string component, bool available)
    {
        if (string.Equals(component, PrimaryBroker.Name, StringComparison.OrdinalIgnoreCase))
        {
            PrimaryBroker.SetAvailability(available);
            return;
        }

        if (string.Equals(component, SecondaryBroker.Name, StringComparison.OrdinalIgnoreCase))
        {
            SecondaryBroker.SetAvailability(available);
            return;
        }

        lock (_gate)
        {
            EventSubscriber? subscriber = _subscribers.FirstOrDefault(existing =>
                string.Equals(existing.Name, component, StringComparison.OrdinalIgnoreCase));
            if (subscriber is null)
                throw new BusinessException($"компонент {component} не зарегистрирован");
            subscriber.SetAvailability(available);
        }
    }

    public async Task<int> RetryPendingAsync(
        string? brokerName = null,
        CancellationToken cancellationToken = default)
    {
        EventBroker[] brokers;
        if (string.IsNullOrWhiteSpace(brokerName))
        {
            brokers = new[] { PrimaryBroker, SecondaryBroker };
        }
        else
        {
            EventBroker? broker = new[] { PrimaryBroker, SecondaryBroker }.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, brokerName, StringComparison.OrdinalIgnoreCase));
            if (broker is null)
                throw new BusinessException($"Broker {brokerName} не зарегистрирован");
            brokers = new[] { broker };
        }

        int pending = 0;
        bool attempted = false;
        foreach (EventBroker broker in brokers)
        {
            if (!broker.IsAvailable)
            {
                if (!string.IsNullOrWhiteSpace(brokerName))
                    throw new BrokerUnavailableException($"Broker {broker.Name} недоступен.");
                continue;
            }

            attempted = true;
            pending += await broker.RetryPendingAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!attempted)
            throw new BusinessException("все Broker недоступны; повторная доставка невозможна");
        return pending;
    }

    /// <summary>
    /// </summary>
    /// <param name="fromBrokerName"></param>
    /// <param name="toBrokerName"></param>
    /// <exception cref="BusinessException"></exception>
    public void TransferPendingEvents(string fromBrokerName, string toBrokerName)
    {
        EventBroker? fromBroker = new[] { PrimaryBroker, SecondaryBroker }.FirstOrDefault(
            b => string.Equals(b.Name, fromBrokerName, StringComparison.OrdinalIgnoreCase));
        EventBroker? toBroker = new[] { PrimaryBroker, SecondaryBroker }.FirstOrDefault(
            b => string.Equals(b.Name, toBrokerName, StringComparison.OrdinalIgnoreCase));

        if (fromBroker is null)
            throw new BusinessException($"Брокер {fromBrokerName} не зарегистрирован");
        if (toBroker is null)
            throw new BusinessException($"Брокер {toBrokerName} не зарегистрирован");
        lock (_gate)
        {
        }
    }

    private static string[] EnumEventTypes() =>
    [
        FlowerDeliveryEventTypes.OrderCreated,
        FlowerDeliveryEventTypes.BouquetPrepared,
        FlowerDeliveryEventTypes.DeliveryArranged,
        FlowerDeliveryEventTypes.FloristAssigned,
        FlowerDeliveryEventTypes.BouquetReserved
    ];
}



// LABA7
public enum ConsensusNodeState
{
    Available,
    Failed
}

public enum ConsensusNodeRole
{
    Follower,
    Leader
}

public sealed class ConsensusNode
{
    private bool _votesYes = true;

    public int Id { get; }
    public ConsensusNodeState State { get; internal set; } = ConsensusNodeState.Available;
    public ConsensusNodeRole Role { get; internal set; } = ConsensusNodeRole.Follower;
    public IReadOnlyList<int> PeerIds { get; }

    internal bool VotesYes => _votesYes;

    internal ConsensusNode(int id, IReadOnlyList<int> peerIds)
    {
        Id = id;
        PeerIds = peerIds;
    }

    internal void SetVote(bool voteYes) => _votesYes = voteYes;
}

public sealed record ConsensusNodeSnapshot(
    int Id,
    ConsensusNodeState State,
    ConsensusNodeRole Role,
    IReadOnlyList<int> PeerIds);

public sealed record ConsensusStatus(
    IReadOnlyList<ConsensusNodeSnapshot> Nodes,
    int? LeaderId,
    int AvailableNodes,
    int Majority);

public sealed record ConsensusElectionResult(
    bool Elected,
    int? LeaderId,
    string? Error = null);

public sealed record ConsensusProposalResult(
    string Value,
    int LeaderId,
    int YesVotes,
    int NoVotes,
    int Majority,
    bool ConsensusAchieved);

public sealed record ConsensusLogEntry(
    DateTimeOffset Timestamp,
    int? NodeId,
    string Action,
    string Details)
{
    public override string ToString() =>
        $"[{Timestamp:HH:mm:ss.fff}] " +
        $"{(NodeId.HasValue ? $"Node {NodeId.Value} " : "")}{Action}: {Details}";
}

public sealed class ConsensusCluster
{
    private readonly object _gate = new();
    private readonly ConsensusNode[] _nodes;
    private readonly Dictionary<int, ConsensusNode> _nodesById;
    private readonly List<ConsensusLogEntry> _logs = new();

    public IReadOnlyList<ConsensusNode> Nodes
    {
        get
        {
            lock (_gate)
                return _nodes.ToArray();
        }
    }

    public IReadOnlyList<ConsensusLogEntry> Logs
    {
        get
        {
            lock (_gate)
                return _logs.ToArray();
        }
    }

    public ConsensusCluster(IEnumerable<int>? nodeIds = null)
    {
        int[] ids = (nodeIds ?? Enumerable.Range(1, 5)).ToArray();
        if (ids.Length == 0)
            throw new ArgumentException("Кластер должен содержать хотя бы один узел.", nameof(nodeIds));
        if (ids.Any(id => id <= 0))
            throw new ArgumentOutOfRangeException(nameof(nodeIds), "Идентификаторы узлов должны быть положительными.");
        if (ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Идентификаторы узлов должны быть уникальными.", nameof(nodeIds));

        _nodes = ids.OrderBy(id => id)
            .Select(id => new ConsensusNode(
                id,
                ids.Where(peerId => peerId != id).OrderBy(peerId => peerId).ToArray()))
            .ToArray();
        _nodesById = _nodes.ToDictionary(node => node.Id);

        foreach (ConsensusNode node in _nodes)
            WriteLog(node.Id, "STATE", "AVAILABLE / FOLLOWER");
    }

    public ConsensusStatus GetStatus()
    {
        lock (_gate)
        {
            return new ConsensusStatus(
                _nodes.Select(node => new ConsensusNodeSnapshot(
                    node.Id, node.State, node.Role, node.PeerIds)).ToArray(),
                _nodes.SingleOrDefault(node => node.Role == ConsensusNodeRole.Leader)?.Id,
                _nodes.Count(node => node.State == ConsensusNodeState.Available),
                GetMajority());
        }
    }

    public ConsensusElectionResult ElectLeader()
    {
        lock (_gate)
            return ElectLeaderLocked();
    }


    public bool CheckHeartbeat(int sourceNodeId, int targetNodeId)
    {
        lock (_gate)
        {
            ConsensusNode source = GetNode(sourceNodeId);
            ConsensusNode target = GetNode(targetNodeId);
            if (source.Id == target.Id)
                throw new BusinessException("Узел не может отправить heartbeat самому себе.");
            if (source.State != ConsensusNodeState.Available)
                throw new BusinessException($"Узел {source.Id} недоступен и не может отправить heartbeat.");

            WriteLog(source.Id, "HEARTBEAT", $"отправлен узлу {target.Id}");
            if (target.State == ConsensusNodeState.Available)
            {
                WriteLog(target.Id, "ALIVE", $"ответ на heartbeat от узла {source.Id}");
                return true;
            }

            WriteLog(target.Id, "NO RESPONSE", $"heartbeat от узла {source.Id}; состояние FAILED");
            return false;
        }
    }


    public void SetNodeAvailability(int nodeId, bool available)
    {
        lock (_gate)
        {
            ConsensusNode node = GetNode(nodeId);
            ConsensusNodeState nextState = available
                ? ConsensusNodeState.Available
                : ConsensusNodeState.Failed;
            if (node.State == nextState)
            {
                WriteLog(node.Id, "STATE", $"состояние не изменилось: {node.State}");
                return;
            }

            bool wasLeader = node.Role == ConsensusNodeRole.Leader;
            if (!available)
                WriteLog(node.Id, "HEARTBEAT TIMEOUT", "узел не ответил на проверку доступности");
            node.State = nextState;
            node.Role = ConsensusNodeRole.Follower;
            WriteLog(node.Id, "STATE", $"{node.State} / {node.Role}");

            if (wasLeader && !available)
                ElectLeaderLocked();
        }
    }

    public void SetVote(int nodeId, bool voteYes)
    {
        lock (_gate)
        {
            ConsensusNode node = GetNode(nodeId);
            node.SetVote(voteYes);
            WriteLog(node.Id, "VOTE CONFIGURED", voteYes ? "YES" : "NO");
        }
    }

    public ConsensusProposalResult Propose(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new BusinessException("Предлагаемое значение не должно быть пустым.");

        lock (_gate)
        {
            ConsensusNode? leader = _nodes.SingleOrDefault(
                node => node.Role == ConsensusNodeRole.Leader &&
                        node.State == ConsensusNodeState.Available);
            if (leader is null)
                throw new BusinessException("Нет доступного лидера; предложение не отправлено.");

            string normalizedValue = value.Trim();
            WriteLog(leader.Id, "PROPOSE", normalizedValue);
            int yesVotes = 0;
            int noVotes = 0;
            foreach (ConsensusNode node in _nodes.Where(
                         candidate => candidate.State == ConsensusNodeState.Available))
            {
                bool voteYes = node.VotesYes;
                if (voteYes)
                    yesVotes++;
                else
                    noVotes++;

                WriteLog(node.Id, voteYes ? "VOTE YES" : "VOTE NO",
                    $"значение «{normalizedValue}» от лидера Node {leader.Id}");
            }

            int majority = GetMajority();
            bool achieved = yesVotes >= majority;
            WriteLog(null, "VOTES", $"YES = {yesVotes}; NO = {noVotes}; Majority = {majority}");
            WriteLog(null, achieved ? "CONSENSUS ACHIEVED" : "CONSENSUS NOT ACHIEVED",
                achieved
                    ? $"принято значение «{normalizedValue}»"
                    : $"недостаточно голосов за значение «{normalizedValue}»");

            return new ConsensusProposalResult(
                normalizedValue, leader.Id, yesVotes, noVotes, majority, achieved);
        }
    }

    private ConsensusElectionResult ElectLeaderLocked()
    {
        WriteLog(null, "ELECTION STARTED", "начат выбор доступного узла с максимальным ID");
        foreach (ConsensusNode node in _nodes)
        {
            node.Role = ConsensusNodeRole.Follower;
            WriteLog(node.Id, "STATE", node.State.ToString().ToUpperInvariant());
        }

        ConsensusNode? leader = _nodes
            .Where(node => node.State == ConsensusNodeState.Available)
            .MaxBy(node => node.Id);
        if (leader is null)
        {
            WriteLog(null, "ELECTION FAILED", "нет доступных узлов");
            return new ConsensusElectionResult(false, null, "Нет доступных узлов.");
        }

        leader.Role = ConsensusNodeRole.Leader;
        WriteLog(leader.Id, "ELECTED", "назначен LEADER");
        return new ConsensusElectionResult(true, leader.Id);
    }

    private ConsensusNode GetNode(int nodeId) =>
        _nodesById.TryGetValue(nodeId, out ConsensusNode? node)
            ? node
            : throw new BusinessException($"Узел {nodeId} не зарегистрирован.");

    private int GetMajority() => _nodes.Length / 2 + 1;

    private void WriteLog(int? nodeId, string action, string details) =>
        _logs.Add(new ConsensusLogEntry(DateTimeOffset.UtcNow, nodeId, action, details));
}
