// Print pages (labels, packing list): the button opens the browser's print dialog. Its own file: the CSP allows no inline code.
document.querySelectorAll('[data-print]').forEach(button => button.addEventListener('click', () => window.print()));
