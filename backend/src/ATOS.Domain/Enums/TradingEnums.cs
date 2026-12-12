namespace ATOS.Domain.Enums;

public enum MarketStatus
{
    PreOpen = 0,
    Open = 1,
    Closed = 2,
    Halted = 3
}

public enum MarketRegime
{
    Bull = 0,
    Bear = 1,
    Sideways = 2,
    HighlyVolatile = 3,
    Crash = 4
}

public enum TradeDirection
{
    NoTrade = 0,
    Buy = 1,
    Sell = 2
}

public enum OrderStatus
{
    Pending = 0,
    Filled = 1,
    Cancelled = 2,
    Rejected = 3
}

public enum AgentStatus
{
    Idle = 0,
    Running = 1,
    Failed = 2
}

public enum DataSourceStatus
{
    Connected = 0,
    Degraded = 1,
    Disconnected = 2
}

public enum EventCategory
{
    Market = 0,
    DataSource = 1,
    Agent = 2,
    Indicator = 3,
    News = 4,
    Pattern = 5,
    Decision = 6,
    Risk = 7,
    Order = 8,
    Position = 9,
    Learning = 10,
    Mcp = 11,
    System = 12
}

public enum EventSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
}
