// Collaboration server placeholder for M04 co-authoring. M00 only needs it running and healthy.
import { Server } from '@hocuspocus/server';

const server = Server.configure({
  port: Number(process.env.PORT ?? 1234),
  quiet: true,
  async onRequest({ request, response }) {
    if (request.url === '/health') {
      response.writeHead(200, { 'Content-Type': 'text/plain' });
      response.end('ok');
      // Rejecting stops Hocuspocus from handling the request any further.
      throw null;
    }
  },
});

server.listen();
