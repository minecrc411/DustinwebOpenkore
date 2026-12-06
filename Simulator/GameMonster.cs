namespace RagBot.Core
{
    public class GameMonster
    {
        public int Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int HP { get; set; }
        public int SP { get; set; }
        public int Exp { get; set; }
        public bool IsAlive { get; set; }
    }
}