// ============================================
// CART MANAGEMENT SYSTEM
// Handles both guest (localStorage) and authenticated user carts
// ============================================

class CartManager {
    constructor() {
        this.isAuthenticated = document.body.dataset.authenticated === 'true';
        // Desktop and mobile headers can both show a badge
        this.cartBadges = document.querySelectorAll('.cart-badge');
        this.cartPreviewItems = document.getElementById('cartPreviewItems');
        
        this.init();
    }
    
    init() {
        // Initialize cart count on page load
        this.updateCartCount();
        this.updateCartPreview();
        
        // Check if user just logged in and merge guest cart
        if (this.isAuthenticated) {
            this.mergeGuestCartOnLogin();
        }
        
        // Listen for storage events (cart updates in other tabs)
        window.addEventListener('storage', (e) => {
            if (e.key === 'guestCart') {
                this.updateCartCount();
                this.updateCartPreview();
            }
        });
        
        // Listen for cart update events from add to cart
        window.addEventListener('cartUpdated', () => {
            this.updateCartCount();
            this.updateCartPreview();
        });
    }
    
    // Get cart items
    async getCartItems() {
        if (this.isAuthenticated) {
            try {
                const response = await fetch('/Cart/api/items');
                if (response.ok) {
                    return await response.json();
                }
            } catch (error) {
                console.error('Error fetching cart items:', error);
            }
            return [];
        } else {
            return JSON.parse(localStorage.getItem('guestCart') || '[]');
        }
    }
    
    // Update cart count badge
    async updateCartCount() {
        const items = await this.getCartItems();
        const count = items.reduce((total, item) => total + (item.quantity || 1), 0);
        
        this.cartBadges.forEach(badge => {
            badge.textContent = count > 99 ? '99+' : count;
            badge.hidden = count === 0;
            badge.style.display = ''; // older page scripts set display inline
        });
        
        // site-header.js animates the badge when the count goes up
        window.dispatchEvent(new CustomEvent('cart:count', { detail: { count } }));
    }
    
    // Update cart preview dropdown
    async updateCartPreview() {
        if (!this.cartPreviewItems) return;
        
        const items = await this.getCartItems();
        
        if (items.length === 0) {
            // The localized empty state lives in the header markup
            const emptyTemplate = document.getElementById('cartPreviewEmptyTemplate');
            this.cartPreviewItems.replaceChildren(emptyTemplate ? emptyTemplate.content.cloneNode(true) : '');
            return;
        }
        
        // Fetch product details for guest cart items
        const cartHtml = await Promise.all(items.map(async (item) => {
            let productData = item;
            
            // For guest cart, we need to fetch product details
            if (!this.isAuthenticated) {
                try {
                    const response = await fetch(`/api/products/${item.productId}`);
                    if (response.ok) {
                        const product = await response.json();
                        productData = {
                            ...item,
                            name: product.name,
                            price: product.price,
                            image: product.images?.[0]?.imageUrl || 'logo_black.png',
                            colorName: item.colorId ? await this.getColorName(item.colorId) : null,
                            sizeName: item.sizeId ? await this.getSizeName(item.sizeId) : null
                        };
                    }
                } catch (error) {
                    console.error('Error fetching product details:', error);
                }
            } else {
                // For authenticated users, normalize the data structure
                productData = {
                    productId: item.productId,
                    name: item.productName,  // API returns productName
                    price: item.price,
                    image: item.imageUrl || 'logo_black.png',
                    colorId: item.colorId,
                    colorName: item.colorName,
                    sizeId: item.sizeId,
                    sizeName: item.sizeName,
                    quantity: item.quantity
                };
            }
            
            return this.renderCartItem(productData);
        }));
        
        this.cartPreviewItems.innerHTML = cartHtml.join('');
        
        // Attach remove handlers
        this.attachRemoveHandlers();
    }
    
    // Render a single cart item
    renderCartItem(item) {
        // Names come from data and could hold anything, so they go into the HTML as text
        const esc = value => String(value).replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);
        const metaParts = [];
        if (item.colorName) metaParts.push(item.colorName);
        if (item.sizeName) metaParts.push(item.sizeName);
        const meta = metaParts.length > 0 ? metaParts.join(' / ') : '';
        
        // Ensure we have valid data
        const productName = item.name || 'Product';
        const productImage = item.image || 'logo_black.png';
        const productPrice = item.price || 0;
        
        return `
            <div class="cart-preview-item" data-product-id="${item.productId}" data-color-id="${item.colorId || ''}" data-size-id="${item.sizeId || ''}">
                <img src="${esc(productImage)}" alt="${esc(productName)}" data-fallback="/img/logo_black.png">
                <div class="cart-item-details">
                    <p class="cart-item-name">${esc(productName)}</p>
                    ${meta ? `<div class="cart-item-meta">${esc(meta)}</div>` : ''}
                    <div class="cart-item-price">
                        ${productPrice ? `${productPrice.toLocaleString('pl-PL', { style: 'currency', currency: 'PLN' })}` : ''}
                        ${item.quantity > 1 ? ` x ${item.quantity}` : ''}
                    </div>
                </div>
                <button type="button" class="mini-cart__remove cart-item-remove" 
                        data-product-id="${item.productId}" 
                        data-color-id="${item.colorId || ''}" 
                        data-size-id="${item.sizeId || ''}"
                        aria-label="${this.cartPreviewItems.dataset.removeText || 'Remove'}"
                        title="${this.cartPreviewItems.dataset.removeText || 'Remove'}">
                    <i class="fa-regular fa-trash-can" aria-hidden="true"></i>
                </button>
            </div>
        `;
    }
    
    // Attach remove button handlers
    attachRemoveHandlers() {
        const removeButtons = this.cartPreviewItems.querySelectorAll('.cart-item-remove');
        removeButtons.forEach(btn => {
            btn.addEventListener('click', async (e) => {
                e.preventDefault();
                e.stopPropagation();
                
                // Get the button element (in case click was on the icon inside)
                const button = e.target.closest('.cart-item-remove');
                if (!button) return;
                
                const productId = parseInt(button.dataset.productId);
                const colorId = button.dataset.colorId ? parseInt(button.dataset.colorId) : null;
                const sizeId = button.dataset.sizeId ? parseInt(button.dataset.sizeId) : null;
                
                await this.removeFromCart(productId, colorId, sizeId);
            });
        });
    }
    
    // Remove item from cart
    async removeFromCart(productId, colorId, sizeId) {
        if (this.isAuthenticated) {
            try {
                const response = await fetch('/Cart/api/remove', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ productId, colorId, sizeId })
                });
                
                if (response.ok) {
                    this.updateCartCount();
                    this.updateCartPreview();
                }
            } catch (error) {
                console.error('Error removing from cart:', error);
            }
        } else {
            let guestCart = JSON.parse(localStorage.getItem('guestCart') || '[]');
            guestCart = guestCart.filter(item => 
                !(item.productId === productId && 
                  item.colorId === colorId && 
                  item.sizeId === sizeId)
            );
            localStorage.setItem('guestCart', JSON.stringify(guestCart));
            this.updateCartCount();
            this.updateCartPreview();
        }
    }
    
    // Add a line to the cart (product cards' quick add). Signed-in shoppers go through the cart API, which
    // checks stock and business-only products; it throws with the server's message when it refuses.
    async addItem({ productId, sizeId = null, colorId = null, packQuantityId = null, quantity = 1 }) {
        if (this.isAuthenticated) {
            const response = await fetch('/Cart/api/add', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ productId, sizeId, colorId, packQuantityId, quantity })
            });
            let result = {};
            try { result = await response.json(); } catch { /* not JSON */ }
            if (!response.ok || result.success === false) {
                throw new Error(result.message || '');
            }
        } else {
            const guestCart = JSON.parse(localStorage.getItem('guestCart') || '[]');
            const same = guestCart.find(item =>
                item.productId === productId &&
                (item.sizeId ?? null) === sizeId &&
                (item.colorId ?? null) === colorId &&
                (item.packQuantityId ?? null) === packQuantityId);
            if (same) {
                same.quantity = (same.quantity || 1) + quantity;
            } else {
                guestCart.push({ productId, sizeId, colorId, packQuantityId, quantity });
            }
            localStorage.setItem('guestCart', JSON.stringify(guestCart));
        }

        await this.updateCartCount();
        this.updateCartPreview();
    }

    // Helper methods to get color/size names
    async getColorName(colorId) {
        try {
            const response = await fetch(`/api/colors/${colorId}`);
            if (response.ok) {
                const color = await response.json();
                return color.displayName || color.name;
            }
        } catch (error) {
            console.error('Error fetching color:', error);
        }
        return null;
    }
    
    async getSizeName(sizeId) {
        try {
            const response = await fetch(`/api/sizes/${sizeId}`);
            if (response.ok) {
                const size = await response.json();
                return size.displayName || size.name;
            }
        } catch (error) {
            console.error('Error fetching size:', error);
        }
        return null;
    }
    
    // Merge guest cart with user cart on login
    async mergeGuestCartOnLogin() {
        const guestCart = JSON.parse(localStorage.getItem('guestCart') || '[]');
        
        if (guestCart.length === 0) return;
        
        try {
            const response = await fetch('/Cart/api/merge', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(guestCart)
            });
            
            if (response.ok) {
                // Clear guest cart after successful merge
                localStorage.removeItem('guestCart');
                this.isAuthenticated = true;
                this.updateCartCount();
                this.updateCartPreview();
                // On the cart page (where sign-in from the cart returns) the list was drawn before the guest's items arrived:
                // draw it again, so the page shows what checkout will charge
                if (document.querySelector('[data-cart-body]')) window.location.reload();
            }
        } catch (error) {
            console.error('Error merging cart:', error);
        }
    }
}

// Initialize cart manager when DOM is ready
document.addEventListener('DOMContentLoaded', () => {
    window.cartManager = new CartManager();
});
