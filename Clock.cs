namespace TuneDock;

// Часы для пауз и задержек внутри программы («прошло 0,4 с», «не чаще раза в 1,5 с»).
// Обычное DateTime.Now прыгает, если перевести время в Windows назад, — тогда задержка тянулась бы до часа
// (например, окно плейлистов не открывалось бы). Эти часы считают время с включения компьютера и назад не идут
static class Clock
{
    public static DateTime Now => DateTime.MinValue.AddMilliseconds(Environment.TickCount64);
}
