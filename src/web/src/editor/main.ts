import { getHostChannel, readSessionFromLocation } from '../shared/host';
import { createEditorApp } from './app';

const element = document.getElementById('editor');
if (element === null) {
  throw new Error('The editor page is missing its editor container.');
}

const channel = getHostChannel();
const webview = (globalThis as { chrome?: { webview?: { postMessageWithAdditionalObjects?: (message: unknown, objects: unknown) => void } } }).chrome
  ?.webview;
const locationSession = readSessionFromLocation();

const app = createEditorApp({
  element,
  channel: {
    postMessage: (message) => {
      channel.postMessage(message);
    },
    postMessageWithAdditionalObjects:
      webview?.postMessageWithAdditionalObjects === undefined
        ? undefined
        : (message, objects) => {
            webview.postMessageWithAdditionalObjects?.(message, objects);
          },
  },
  locationSession: locationSession === '' ? undefined : locationSession,
  origin: location.origin,
});

channel.addEventListener('message', (event) => {
  app.handleHostMessage(event.data);
});
