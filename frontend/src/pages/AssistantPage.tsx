import { useState } from 'react';
import { MessageSquare, Send } from 'lucide-react';
import { api } from '../services/api';
import { Button, Card, CardContent, CardHeader } from '../components/ui/primitives';

interface ChatMessage {
  role: 'user' | 'assistant';
  text: string;
}

const SAMPLE_PROMPTS = [
  'Why did we buy Reliance?',
  "What is today's highest confidence trade?",
  'Why was this trade rejected?',
  'Show all losing trades caused by low volume.',
];

export function AssistantPage() {
  const [messages, setMessages] = useState<ChatMessage[]>([
    {
      role: 'assistant',
      text: 'ATOS AI Quant Assistant online. Ask me about any trade decision, rejection reason, highest confidence setup, or historical losing trades.',
    },
  ]);
  const [input, setInput] = useState('');
  const [loading, setLoading] = useState(false);

  const ask = async (q: string) => {
    if (!q.trim()) return;
    setMessages((m) => [...m, { role: 'user', text: q }]);
    setInput('');
    setLoading(true);
    try {
      const res = await api.askAssistant(q);
      setMessages((m) => [...m, { role: 'assistant', text: res.answer }]);
    } catch {
      setMessages((m) => [...m, { role: 'assistant', text: 'Unable to reach ATOS AI Assistant endpoint.' }]);
    } finally {
      setLoading(false);
    }
  };

  return (
    <Card className="flex h-[calc(100vh-11rem)] flex-col">
      <CardHeader className="flex items-center gap-2">
        <MessageSquare className="h-5 w-5 text-sky-400" />
        <div>
          <h2 className="text-sm font-semibold text-slate-100">ATOS AI Quant Assistant</h2>
          <p className="text-xs text-slate-400">Grounded directly in trade decisions, Shoonya orders, and learning memory</p>
        </div>
      </CardHeader>
      <CardContent className="flex flex-1 flex-col gap-3 overflow-hidden">
        <div className="flex flex-wrap gap-2">
          {SAMPLE_PROMPTS.map((p) => (
            <button
              key={p}
              onClick={() => ask(p)}
              className="rounded-full border border-slate-700 bg-slate-900 px-3 py-1 text-xs text-sky-300 hover:border-sky-500"
            >
              {p}
            </button>
          ))}
        </div>

        <div className="flex-1 space-y-3 overflow-y-auto rounded-lg border border-slate-800 bg-[#070b12] p-3">
          {messages.map((m, idx) => (
            <div key={idx} className={`flex ${m.role === 'user' ? 'justify-end' : 'justify-start'}`}>
              <div
                className={`max-w-[80%] whitespace-pre-wrap rounded-xl px-3.5 py-2.5 text-xs ${
                  m.role === 'user'
                    ? 'bg-sky-500 font-medium text-slate-950'
                    : 'border border-slate-800 bg-slate-900 text-slate-200'
                }`}
              >
                {m.text}
              </div>
            </div>
          ))}
          {loading && <div className="text-xs text-slate-400">Querying ATOS decision &amp; learning memory...</div>}
        </div>

        <form
          onSubmit={(e) => {
            e.preventDefault();
            ask(input);
          }}
          className="flex gap-2"
        >
          <input
            value={input}
            onChange={(e) => setInput(e.target.value)}
            placeholder="Ask about any trade, indicator, rejection, or learning pattern..."
            className="flex-1 rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-xs text-slate-100 outline-none focus:border-sky-500"
          />
          <Button type="submit" disabled={loading}>
            <Send className="h-3.5 w-3.5" /> Ask
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
